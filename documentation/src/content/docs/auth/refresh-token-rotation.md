---
title: "Refresh-token rotation & reuse detection"
description: "Why refresh tokens rotate, how token families detect theft, how a conditional UPDATE makes concurrent refreshes safe, and the Postgres test that proves exactly one winner."
sidebar:
  order: 4
---

## The threat

A refresh token lives for 7 days. If it's stolen (from a leaky log, an XSS'd `localStorage`, a
copied backup), the thief can mint access tokens for a week. **Rotation** limits the damage:

- Every refresh **consumes** the presented token and issues a new one.
- A consumed token is **never deleted**, only marked revoked.
- If a revoked token is ever presented again, someone is replaying it. The server can't tell
  whether the thief or the victim holds the latest token, so it **revokes the entire family**.
  Both get logged out, and the real user logs in again (new family). The thief is out.

```mermaid
sequenceDiagram
    participant U as Legit client
    participant X as Attacker (stole R1)
    participant S as Server

    U->>S: login
    S-->>U: R1 (family F)
    U->>S: refresh R1
    S-->>U: R2 (R1 revoked: "rotated", ReplacedBy=R2)
    X->>S: refresh R1 (stolen copy)
    S->>S: R1 already revoked → reuse!
    S->>S: revoke every token in family F ("reuse-detected")
    S-->>X: 401
    U->>S: refresh R2
    S-->>U: 401 (family revoked) → user logs in again
```

## The entity

```csharp
public class RefreshToken
{
  public Guid Id { get; set; } = Guid.NewGuid();
  public Guid UserId { get; set; }
  public Guid FamilyId { get; set; }            // all tokens from one login
  public string TokenHash { get; set; } = default!;   // SHA-256 hex, unique
  public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
  public DateTime ExpiresAtUtc { get; set; }
  public DateTime? RevokedAtUtc { get; set; }
  public Guid? ReplacedByTokenId { get; set; }  // the chain: R1 → R2 → R3
  public string? RevocationReason { get; set; } // "rotated" | "logout" | "logout-all" | "reuse-detected" | "password-*"
}
```

## `AuthService.RefreshAsync`

```csharp
public async Task<AuthTokenDto?> RefreshAsync(RefreshRequest request, CancellationToken ct = default)
{
    if (string.IsNullOrWhiteSpace(request.RefreshToken)) return null;

    var stored = await _refreshTokens.GetByHashAsync(_tokens.HashRefreshToken(request.RefreshToken), ct);
    if (stored is null) return null;                                       // unknown → 401

    // a token that was already rotated is being replayed - either a thief or a
    // client that lost the response. Either way the entire chain is suspect.
    if (stored.RevokedAtUtc is not null)
    {
        await _refreshTokens.RevokeFamilyAsync(stored.FamilyId, "reuse-detected", ct);
        return null;
    }

    if (stored.ExpiresAtUtc <= DateTime.UtcNow) return null;              // expired → 401

    var user = await _users.FindByIdAsync(stored.UserId.ToString());
    if (user is null) return null;

    var roles = await _users.GetRolesAsync(user);
    var (accessToken, accessExpires) = _tokens.CreateAccessToken(user.Id, user.Email!, roles);
    var (replacement, rawRefresh, refreshExpires) = NewRefreshToken(user.Id, stored.FamilyId);  // same family

    // two requests presenting the same token race here; only one may win the rotation.
    // The loser is treated exactly like a replay of an already-rotated token.
    if (!await _refreshTokens.RotateAsync(stored, replacement, ct))
    {
        await _refreshTokens.RevokeFamilyAsync(stored.FamilyId, "reuse-detected", ct);
        return null;
    }

    return new AuthTokenDto(accessToken, accessExpires, rawRefresh, refreshExpires, ToDto(user, roles));
}
```

| Step | Outcome |
|---|---|
| Hash the presented token, look it up | Unknown → `null` (401) |
| Already revoked | **Reuse**: revoke family → 401 |
| Expired | 401 (no family revocation: expiry isn't an attack) |
| Issue access token + replacement **in the same family** | |
| `RotateAsync` loses a race | Treated as reuse → revoke family → 401 |

:::note["A client that lost the response"]
The comment admits a real-world cost: if the network drops the refresh *response*, the client
still holds the old token and retries it, which looks like reuse and signs the user out. That's the
price of strict rotation. Some systems allow a short **grace period** (e.g. the immediately
previous token is accepted once within 30 s). StudyApp chooses strictness.
:::

## `RefreshTokenRepository.RotateAsync`: the race-safe part

```csharp
public async Task<bool> RotateAsync(RefreshToken current, RefreshToken replacement, CancellationToken ct = default)
{
    var now = DateTime.UtcNow;

    // the revoke and the insert either both land or neither does, so a crash can never
    // consume a token without issuing its replacement
    await using var transaction = await _context.Database.BeginTransactionAsync(ct);

    // conditional UPDATE instead of mutating the tracked entity: if two refreshes race,
    // Postgres makes the second wait on the row lock, re-checks RevokedAtUtc IS NULL and
    // updates nothing — so exactly one caller gets a replacement token
    var claimed = await _context.RefreshTokens
        .Where(t => t.Id == current.Id && t.RevokedAtUtc == null)
        .ExecuteUpdateAsync(s => s
            .SetProperty(t => t.RevokedAtUtc, now)
            .SetProperty(t => t.ReplacedByTokenId, replacement.Id)
            .SetProperty(t => t.RevocationReason, "rotated"), ct);

    if (claimed == 0) return false; // disposing the transaction rolls it back

    _context.RefreshTokens.Add(replacement);
    await _context.SaveChangesAsync(ct);
    await transaction.CommitAsync(ct);
    return true;
}
```

The SQL is:

```sql
UPDATE "RefreshTokens"
SET "RevokedAtUtc" = @now, "ReplacedByTokenId" = @replacement, "RevocationReason" = 'rotated'
WHERE "Id" = @id AND "RevokedAtUtc" IS NULL;
```

Why this is correct under concurrency:

1. Two requests A and B present the same token at the same moment. Both pass the in-memory
   `RevokedAtUtc is null` check (they read before either wrote).
2. A's `UPDATE` takes the **row lock** and changes 1 row.
3. B's `UPDATE` **waits** for A's lock. When A commits, Postgres (READ COMMITTED) **re-evaluates**
   B's `WHERE` against the new row version. `RevokedAtUtc IS NULL` is now false, so 0 rows.
4. B gets `claimed == 0`, its transaction rolls back (no replacement inserted), and
   `RefreshAsync` treats it as reuse.

A naive version (`current.RevokedAtUtc = now; SaveChanges()`) would let **both** succeed and
mint two valid tokens from one. That's a fork in the chain an attacker could exploit.

:::tip[Pattern to reuse]
**"Claim with a conditional UPDATE and check the affected row count"** is the general recipe for
"exactly once" in a relational database: one-time codes, coupon redemption, job claiming. No
explicit locking or retry loop is needed.
:::

## Revoking families and users

```csharp
public async Task RevokeFamilyAsync(Guid familyId, string reason, CancellationToken ct = default)
{
    var now = DateTime.UtcNow;
    // set-based update: a replay attempt must revoke every descendant at once,
    // and it must not be defeated by stale tracked entities in this context
    await _context.RefreshTokens
        .Where(t => t.FamilyId == familyId && t.RevokedAtUtc == null)
        .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, now).SetProperty(t => t.RevocationReason, reason), ct);
}
```

`ExecuteUpdateAsync` (EF Core 7+) runs a single SQL `UPDATE` without loading entities. It's
faster, and it ignores whatever is in the change tracker, which matters because the tracked
`stored` entity is stale by now. `RevokeAllForUserAsync` is the same with `UserId`.

## The Postgres-only test

The InMemory provider can't run `ExecuteUpdateAsync` or real transactions, so unit tests use
`FakeRefreshTokenRepository` (which has a `LoseNextRotation` switch to simulate the race). The
real behaviour is proven against Postgres in `RefreshTokenRotationPostgresTests`:

```csharp
[SkippableFact]
public async Task Concurrent_rotations_of_one_token_have_exactly_one_winner()
```

It's skipped unless `STUDYAPP_TEST_PG` points at a database:

```bash
STUDYAPP_TEST_PG="Host=localhost;Port=5433;Username=postgres;Password=postgres" dotnet test
```

It creates a throwaway database (`studyapp_test_<guid>`), applies the real migrations, seeds one
token, and fires **8 concurrent** `RotateAsync` attempts, each with its own `AppDbContext` and
connection (like 8 simultaneous requests). It asserts that exactly one returns `true` and that the
table holds exactly 2 rows (the original plus one replacement), then drops the database.
