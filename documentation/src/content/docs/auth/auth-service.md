---
title: "AuthService, line by line"
description: "Register, login with lockout, refresh, change password, logout, password reset and email confirmation — every method of AuthService explained with the anti-enumeration reasoning behind each branch."
sidebar:
  order: 3
---

`StudyApp.Infrastructure/Identity/AuthService.cs` (340 lines) implements `IAuthService`. It sits in
Infrastructure because it depends on `UserManager<AppUser>`, an Identity type.

## Constants and dependencies

```csharp
private static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(7);

// dead tokens are kept for a month so a late replay is still recognised as
// reuse instead of looking like an unknown token, then they are deleted
private static readonly TimeSpan RefreshTokenRetention = TimeSpan.FromDays(30);

public AuthService(UserManager<AppUser> users, RoleManager<IdentityRole<Guid>> roles, ITokenService tokens,
    IRefreshTokenRepository refreshTokens, IInviteService invites, IEmailSender email, AuthOptions options)
```

## `RegisterAsync`

```csharp
public async Task<RegisterResult> RegisterAsync(RegisterRequest request, CancellationToken ct = default)
{
    if (!_options.AllowRegistration)
        throw new InvalidOperationException("New accounts are closed right now.");

    var email = request.Email.Trim();

    if (_options.InviteOnly && !await MayRegisterAsync(email, request.InviteToken, ct))
        throw new InvalidOperationException("You need an invitation to create an account. …");

    // validate the password before looking the email up: otherwise "weak password -> 400"
    // vs "existing email -> 202" would tell an attacker which emails are registered
    await EnsurePasswordAllowedAsync(email, request.Password);
```

Sign-up is **invite-only** by default: [Roles & email flows](../roles-and-email/#invitations) explains
how the check works.

**Order matters for privacy.** If the email were checked first, the response for an existing
email (202) and a weak password (400) would differ only for registered emails.

```csharp
    var existing = await _users.FindByEmailAsync(email);
    if (existing is not null)
    {
        // without email confirmation the caller gets tokens back, so there is no way to
        // answer a duplicate without saying so; the register rate limit bounds the probing
        if (!_options.RequireConfirmedEmail)
            throw new InvalidOperationException("An account with that email already exists.");

        // same 202 as a fresh registration; only the mailbox owner learns what happened
        if (existing.EmailConfirmed) await SendAccountExistsEmailAsync(existing, ct);
        else await SendConfirmationEmailAsync(existing, ct);
        return new RegisterResult(null);
    }
```

Two modes:

| `RequireConfirmedEmail` | Duplicate email → | Why |
|---|---|---|
| `false` (default) | **400** "already exists" | A new account gets tokens immediately (201), so a duplicate can't look identical. The 5/min rate limit bounds enumeration |
| `true` | **202** and an email to the address | New and existing look identical to the caller. The real owner gets "you already have an account (reset here)" or a fresh confirmation link |

```csharp
    var user = new AppUser
    {
        UserName = email,
        Email = email,
        DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? email.Split('@')[0] : request.DisplayName.Trim()
    };

    var created = await _users.CreateAsync(user, request.Password);
    if (!created.Succeeded)
        throw new InvalidOperationException(string.Join(" ", created.Errors.Select(e => e.Description)));

    await _invites.MarkUsedAsync(email, ct);

    // sent even when confirmation is optional, so admins (who must be confirmed) can confirm
    await SendConfirmationEmailAsync(user, ct);

    if (_options.RequireConfirmedEmail) return new RegisterResult(null);

    return new RegisterResult(await IssueAsync(user, Guid.NewGuid(), ct));
}
```

- `CreateAsync(user, password)` hashes the password (PBKDF2), validates uniqueness and inserts.
- A confirmation email is **always** sent: admin rights require a confirmed email even when login
  doesn't.
- `IssueAsync(user, Guid.NewGuid())` issues tokens in a **new family**.

### `EnsurePasswordAllowedAsync`

```csharp
private async Task EnsurePasswordAllowedAsync(string email, string password)
{
    var probe = new AppUser { UserName = email, Email = email };
    var errors = new List<string>();
    foreach (var validator in _users.PasswordValidators)
    {
        var result = await validator.ValidateAsync(_users, probe, password);
        errors.AddRange(result.Errors.Select(e => e.Description));
    }
    if (errors.Count > 0) throw new InvalidOperationException(string.Join(" ", errors));
}
```

Runs Identity's configured password validators **without creating a user**, against a throwaway
probe object. Policy: ≥ 10 chars, digit, upper, lower.

## `LoginAsync`

```csharp
public async Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken ct = default)
{
    var user = await _users.FindByEmailAsync(request.Email.Trim());
    if (user is null) return LoginResult.Fail(LoginFailure.InvalidCredentials);

    // the Lockout.* values in Program.cs are inert on their own: CheckPasswordAsync
    // only compares hashes and never touches the counters, so both the check and
    // the bookkeeping have to happen here
    if (await _users.IsLockedOutAsync(user)) return LoginResult.Fail(LoginFailure.InvalidCredentials);

    if (!await _users.CheckPasswordAsync(user, request.Password))
    {
        await _users.AccessFailedAsync(user); // the fifth failure sets LockoutEnd
        return LoginResult.Fail(LoginFailure.InvalidCredentials);
    }
```

The comment highlights a classic Identity trap. **`SignInManager.PasswordSignInAsync`** handles
lockout for you, but this API uses `AddIdentityCore` (no `SignInManager`), and
**`UserManager.CheckPasswordAsync` ignores lockout entirely**. So:

1. Refuse if currently locked out.
2. Check the password, and on failure **increment** the counter (`AccessFailedAsync`). The 5th
   consecutive failure sets `LockoutEnd = now + 15 min`.
3. All three failure paths (unknown email, locked, wrong password) return the **same**
   `InvalidCredentials`, so a caller can't tell them apart.

```csharp
    // lockout is meant for *consecutive* failures - without this reset, five typos
    // spread over months would still lock the account
    if (await _users.GetAccessFailedCountAsync(user) > 0)
        await _users.ResetAccessFailedCountAsync(user);

    // only after the password checked out, so this cannot be used to probe accounts
    if (_options.RequireConfirmedEmail && !user.EmailConfirmed)
        return LoginResult.Fail(LoginFailure.EmailNotConfirmed);

    await SyncAdminRoleAsync(user);

    // a login is a new device: own family, so revoking it later cannot sign
    // the user out of their other devices
    return LoginResult.Ok(await IssueAsync(user, Guid.NewGuid(), ct));
}
```

- Reset the counter on success.
- `EmailNotConfirmed` (→ 403) is revealed **only after a correct password**, so it doesn't leak
  whether an address exists.
- Sync the admin role ([Roles & email](../roles-and-email/)).
- **Each login starts a new token family**: logging out on the laptop doesn't log out the phone.

:::note[Timing]
An unknown email returns immediately, while a known one runs a PBKDF2 hash check (tens of ms).
That timing difference can reveal registered emails to a patient attacker. Hashing a dummy
password on the unknown-email path equalises it. The rate limit makes the attack slow either way.
:::

## `IssueAsync`

```csharp
private async Task<AuthTokenDto> IssueAsync(AppUser user, Guid familyId, CancellationToken ct)
{
    var roles = await _users.GetRolesAsync(user);
    var (accessToken, accessExpires) = _tokens.CreateAccessToken(user.Id, user.Email!, roles);
    var (record, rawRefresh, refreshExpires) = NewRefreshToken(user.Id, familyId);

    await _refreshTokens.AddAsync(record, ct);
    await _refreshTokens.PruneExpiredAsync(user.Id, DateTime.UtcNow - RefreshTokenRetention, ct);

    return new AuthTokenDto(accessToken, accessExpires, rawRefresh, refreshExpires, ToDto(user, roles));
}

private (RefreshToken Record, string Raw, DateTime ExpiresAtUtc) NewRefreshToken(Guid userId, Guid familyId)
{
    var raw = _tokens.CreateRefreshToken();
    var expires = DateTime.UtcNow.Add(RefreshTokenLifetime);
    var record = new RefreshToken { UserId = userId, FamilyId = familyId, TokenHash = _tokens.HashRefreshToken(raw), ExpiresAtUtc = expires };
    return (record, raw, expires);
}
```

- The **raw** refresh token goes to the client exactly once. Only its hash is stored.
- **Bounded cleanup**: each issue deletes this user's tokens that expired more than 30 days ago.
  The table can't grow without bound, and recently dead tokens are kept so that replays are still
  *recognised* as reuse.

## `RefreshAsync`

Explained in depth in [Refresh-token rotation](../refresh-token-rotation/).

## `ChangePasswordAsync`

```csharp
var result = await _users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
if (!result.Succeeded) return false;

// a password change is the user saying "assume every existing session is suspect"
await _refreshTokens.RevokeAllForUserAsync(userId, "password-changed", ct);
return true;
```

The current password is required, and **every** refresh token of the user is revoked: all devices
must log in again (their access tokens expire within 15 min).

## `LogoutAsync` / `LogoutAllAsync`

```csharp
public async Task LogoutAsync(LogoutRequest request, CancellationToken ct = default)
{
    if (string.IsNullOrWhiteSpace(request.RefreshToken)) return;
    var stored = await _refreshTokens.GetByHashAsync(_tokens.HashRefreshToken(request.RefreshToken), ct);
    if (stored is null) return;

    // the family, not the single row: leaving siblings alive would let a slightly
    // stale copy of this device's token keep working after logout
    await _refreshTokens.RevokeFamilyAsync(stored.FamilyId, "logout", ct);
}

public Task LogoutAllAsync(Guid userId, CancellationToken ct = default) =>
    _refreshTokens.RevokeAllForUserAsync(userId, "logout-all", ct);
```

- Logout is **idempotent** (unknown token → no-op → 204) and **anonymous**, because an expired
  access token must not prevent logging out. Possession of the refresh token is the proof.
- It revokes the **family** (this device's chain), not just one row.
- `logout-all` requires authentication and revokes every family of the user.

## Password reset

```csharp
public async Task RequestPasswordResetAsync(ForgotPasswordRequest request, CancellationToken ct = default)
{
    var user = await _users.FindByEmailAsync(request.Email.Trim());
    if (user is null) return;                                         // silent: 202 either way

    // when confirmation is enforced, never mail a reset link to an address nobody verified
    if (_options.RequireConfirmedEmail && !user.EmailConfirmed) return;

    var token = EncodeToken(await _users.GeneratePasswordResetTokenAsync(user));
    var link = _options.FrontendLink("reset-password", ("email", user.Email!), ("token", token));
    await _email.SendAsync(user.Email!, "Reset your StudyApp password", /* html with link */, ct);
}

public async Task<bool> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default)
{
    var user = await _users.FindByEmailAsync(request.Email.Trim());
    if (user is null || DecodeToken(request.Token) is not { } token) return false;

    // also rotates the security stamp, which invalidates any other outstanding reset link
    var result = await _users.ResetPasswordAsync(user, token, request.NewPassword);
    if (!result.Succeeded) return false;

    await _refreshTokens.RevokeAllForUserAsync(user.Id, "password-reset", ct);

    // proving control of the mailbox is enough to lift a lockout caused by someone guessing
    await _users.ResetAccessFailedCountAsync(user);
    await _users.SetLockoutEndDateAsync(user, null);
    return true;
}
```

- Identity's reset token is time-limited (1 day by default with the default token providers)
  and tied to the **security stamp**. Resetting the password changes the stamp, which
  invalidates every other outstanding link.
- A successful reset **ends all sessions** and **lifts a lockout**. An attacker guessing
  passwords can lock you out, and proving you own the mailbox unlocks the account.

### Token encoding for URLs

```csharp
// Identity tokens contain '+', '/' and '='; base64url keeps them intact through URLs and routers
private static string EncodeToken(string token) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(token));

private static string? DecodeToken(string? encoded)
{
    if (string.IsNullOrWhiteSpace(encoded)) return null;
    try { return Encoding.UTF8.GetString(Base64Url.DecodeFromChars(encoded)); }
    catch (FormatException) { return null; }                    // garbage → "invalid link", not a 500
}

// AuthOptions
public string FrontendLink(string path, params (string Key, string Value)[] query) =>
    $"{FrontendBaseUrl.TrimEnd('/')}/{path}?" +
    string.Join("&", query.Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value)}"));
```

`System.Buffers.Text.Base64Url` (new in .NET 9) wraps Identity's token. The link points at the
**Angular** route (`http://localhost:4200/reset-password?email=…&token=…`), which then calls
`POST /api/auth/reset-password`. `params (string Key, string Value)[]` takes any number of
named-tuple query pairs.

## Email confirmation

```csharp
public async Task<bool> ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken ct = default)
{
    var user = await _users.FindByIdAsync(request.UserId.ToString());
    if (user is null || DecodeToken(request.Token) is not { } token) return false;
    if (user.EmailConfirmed) return true; // a second click on the same link is not an error

    var result = await _users.ConfirmEmailAsync(user, token);
    return result.Succeeded;
}

public async Task ResendConfirmationAsync(ResendConfirmationRequest request, CancellationToken ct = default)
{
    var user = await _users.FindByEmailAsync(request.Email.Trim());
    if (user is null || user.EmailConfirmed) return;   // silent
    await SendConfirmationEmailAsync(user, ct);
}
```

## Test coverage

`StudyApp.Tests/AuthServiceTests.cs` builds a real `UserManager` over the InMemory database with
`IdentitySetup.ConfigureOptions`, plus `FakeRefreshTokenRepository` and `CapturingEmailSender`
(which parses links out of the captured HTML):

| Test | Behaviour |
|---|---|
| `Register_returns_tokens_and_sends_a_confirmation_email` | Happy path |
| `Register_rejects_a_duplicate_email_when_confirmation_is_optional` | 400 mode |
| `Register_rejects_a_weak_password` | Policy |
| `With_confirmation_required_register_looks_the_same_for_new_and_existing_emails` | Anti-enumeration |
| `With_confirmation_required_login_waits_for_the_email_to_be_confirmed` | 403 path |
| `Five_consecutive_failures_lock_the_account` | Manual lockout bookkeeping |
| `A_successful_login_resets_the_failure_count` | Consecutive semantics |
| `Refresh_rotates_and_a_replayed_token_revokes_the_whole_family` | Reuse detection |
| `Losing_a_concurrent_rotation_is_treated_as_reuse` | Race handling |
| `Logout_revokes_only_that_devices_family` | Per-device logout |
| `Admin_role_requires_a_listed_and_confirmed_email` | Role sync |
| `Password_reset_changes_the_password_and_ends_existing_sessions` | Reset |
| `Password_reset_lifts_a_lockout` | Reset unlocks |
| `Forgot_password_for_an_unknown_email_sends_nothing` | Silent unknowns |
| `Garbage_reset_tokens_are_rejected` (theory) | `DecodeToken` robustness |
