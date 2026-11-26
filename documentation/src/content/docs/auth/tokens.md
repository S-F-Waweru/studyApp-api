---
title: "Tokens: TokenService & JWT validation"
description: "What a JWT is, how TokenService signs access tokens and generates opaque refresh tokens, why refresh tokens are hashed, and how the bearer handler validates — line by line."
sidebar:
  order: 2
---

## JWT in one minute

A **JSON Web Token** is three base64url parts joined by dots: `header.payload.signature`.

```text
eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9 . eyJzdWIiOiI3ZjNj…IiwiZXhwIjoxNzY0…fQ . 4qN0c…
        { "alg": "HS256" }                { "sub": "7f3c…", "email": "…",          HMAC-SHA256(header.payload,
                                            "role": "Admin", "exp": 1764…,           signing key)
                                            "iss": "studyapp-api", "aud": "studyapp-angular" }
```

- Anyone can **read** the payload (it's only encoded, not encrypted). Never put secrets in it.
- Nobody can **change** it without the signing key: the signature would no longer match.
- The server needs **no database lookup** to validate it. That's the point, and also the reason
  it can't be revoked early.

## `TokenService`

`StudyApp.Infrastructure/Identity/TokenService.cs`

### Construction

```csharp
public TokenService(JwtOptions options)
{
   _options = options;
   if (Encoding.UTF8.GetByteCount(options.SigningKey) < 32)
       throw new ArgumentException("Jwt:SigningKey must be at least 32 bytes. Set Jwt__SigningKey as an environment variable.");

   _credentials = new SigningCredentials(
       new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SigningKey)),
       SecurityAlgorithms.HmacSha256);
}

// Program.cs sets RoleClaimType to this, so [Authorize(Roles = ...)] reads it directly
public const string RoleClaim = "role";
```

The same 32-byte check as `Program.cs` (defence in depth, e.g. if a test constructs it directly).
`JwtOptions` is the singleton registered in `Program.cs`, so the signer and the validator share
one key.

### `CreateAccessToken`

```csharp
public (string Token, DateTime ExpiresAtUtc) CreateAccessToken(Guid userId, string email, IEnumerable<string> roles)
{
    var expires = DateTime.UtcNow.AddMinutes(_options.AccessTokenMinutes);   // 15 by default

    var claims = new List<Claim>
    {
        new(JwtRegisteredClaimNames.Sub, userId.ToString()),                 // who
        new(JwtRegisteredClaimNames.Email, email),
        new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())          // unique token id
    };
    // roles ride in the token, so a role change takes effect on the next refresh (≤ AccessTokenMinutes)
    claims.AddRange(roles.Select(role => new Claim(RoleClaim, role)));

    var token = new JwtSecurityToken(
        issuer: _options.Issuer,            // "studyapp-api"
        audience: _options.Audience,        // "studyapp-angular"
        notBefore: DateTime.UtcNow,
        expires: expires,
        claims: claims,
        signingCredentials: _credentials);

    return (new JwtSecurityTokenHandler().WriteToken(token), expires);
}
```

| Claim | Purpose |
|---|---|
| `sub` | The user id. `HttpContextCurrentUser` reads it, and ownership filters use it |
| `email` | Convenience for clients |
| `jti` | Unique id per token (would enable a deny-list if ever needed) |
| `role` (0..n) | One claim per role. `[Authorize(Roles = "Admin")]` matches it |
| `iss`, `aud`, `nbf`, `exp` | Standard: issuer, audience, not-before, expiry |

The method returns a **tuple** `(Token, ExpiresAtUtc)` so the client knows when to refresh
without decoding the JWT.

:::note[Roles are a snapshot]
Roles are baked into the token at issue time, read from the Identity role tables. A refresh
re-reads them, so a role changed **in the database** takes effect within 15 minutes. But
`SyncAdminRoleAsync`, which applies `Auth:AdminEmails` to the database, runs only on
**login**. Adding or removing an email in config therefore has no effect until that user
logs in again. A removed admin keeps refreshing admin tokens for up to 7 days. Calling the
sync in `RefreshAsync` too would close that window.
:::

### `CreateRefreshToken`: opaque on purpose

```csharp
// opaque and high-entropy — deliberately not a JWT, so there are no claims in it
// to tamper with and no signature for an attacker to attack
public string CreateRefreshToken()
{
    // 256 bits of entropy, URL-safe
    var bytes = RandomNumberGenerator.GetBytes(32);

    return Convert.ToBase64String(bytes)
        .Replace('+', '-')
        .Replace('/', '_')
        .TrimEnd('=');
}
```

- `RandomNumberGenerator` is the **cryptographically secure** RNG (never `new Random()` for secrets).
- 32 bytes = 256 bits: unguessable.
- Base64**url** (`-`, `_`, no padding) so it survives URLs and headers unchanged.
- **Not a JWT**: the refresh token's meaning lives in the database row. It can be revoked and
  has no claims to forge.

### `HashRefreshToken`

```csharp
// the only form the database ever sees
public string HashRefreshToken(string refreshToken) =>
    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken)));
```

The database stores **only the SHA-256** (64 hex chars). A leaked database backup doesn't yield
usable refresh tokens. Lookup works by hashing the presented token and searching by hash
(unique index).

:::tip[Why SHA-256 and not bcrypt?]
Passwords are low-entropy and need *slow* hashes (Identity uses PBKDF2) to resist guessing.
A 256-bit random token can't be guessed, so a fast hash is sufficient and allows an indexed
lookup.
:::

## Validation (Program.cs)

```csharp
options.MapInboundClaims = false;
options.TokenValidationParameters = new TokenValidationParameters
{
    ValidateIssuer = true,            ValidIssuer = jwt.Issuer,
    ValidateAudience = true,          ValidAudience = jwt.Audience,
    ValidateIssuerSigningKey = true,  IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
    ValidateLifetime = true,          ClockSkew = TimeSpan.Zero,
    NameClaimType = "sub",            RoleClaimType = TokenService.RoleClaim
};
```

Each request with `Authorization: Bearer <token>`:

1. Parse the three parts, then recompute HMAC-SHA256 over `header.payload` with the key. A
   mismatch → 401.
2. `iss` == `studyapp-api`, `aud` == `studyapp-angular`, `exp` > now (no skew).
3. Build a `ClaimsPrincipal` from the claims **as named in the token** (`MapInboundClaims = false`).
4. `NameClaimType`/`RoleClaimType` tell ASP.NET where `User.Identity.Name` and `IsInRole` look.

A missing or invalid token on a protected endpoint returns **401 with an empty body** (the
challenge response isn't wrapped in the `ApiResponse` envelope). A valid token without the
required role returns **403**.

## Configuration

| Key | Default | Notes |
|---|---|---|
| `Jwt:Issuer` | `studyapp-api` | |
| `Jwt:Audience` | `studyapp-angular` | |
| `Jwt:AccessTokenMinutes` | 15 | |
| `Jwt:SigningKey` | *(none)* | **Required outside Development**, ≥ 32 bytes. Use `JWT_SIGNING_KEY` in `.env` for Docker, or user-secrets locally (`dotnet user-secrets set Jwt:SigningKey "<random 48+ chars>"`) |
