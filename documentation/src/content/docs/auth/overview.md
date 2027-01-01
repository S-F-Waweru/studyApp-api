---
title: "Authentication & security overview"
description: "The auth architecture in one page — Identity for accounts, short-lived JWT access tokens, rotating refresh tokens, secure-by-default authorization, rate limits, lockout, roles, email flows — and how a request becomes a user id."
sidebar:
  order: 1
---

## The pieces

| Concern | Mechanism | Where |
|---|---|---|
| Accounts, password hashing, lockout, email/reset tokens | ASP.NET Core **Identity** (`UserManager<AppUser>`) | `Infrastructure/Identity`, `IdentitySetup` |
| Proving who you are on each request | **JWT access token**, 15 min, HMAC-SHA256 | `TokenService`, `Program.cs` JWT bearer |
| Staying signed in | **Refresh token**, 7 days, opaque, stored as SHA-256, rotated on every use | `AuthService.RefreshAsync`, `RefreshTokenRepository` |
| Default deny | **Fallback authorization policy**: authenticated user required everywhere | `Program.cs` |
| Per-user data | **Global query filters** + `RetrievalFilter` | [AppDbContext & ownership](../../data/appdbcontext-and-ownership/) |
| Guessing protection | Per-IP **rate limits** + per-account **lockout** | `Program.cs`, `AuthService.LoginAsync` |
| Admin powers | `Admin` **role** from config, confirmed emails only | `AuthService.SyncAdminRoleAsync` |
| Account recovery | Email confirmation + password reset links | `AuthService`, `IEmailSender` |

## Login to API call

```mermaid
sequenceDiagram
    autonumber
    participant B as Browser (Angular)
    participant A as AuthController
    participant S as AuthService
    participant I as Identity (UserManager)
    participant T as TokenService
    participant DB as Postgres
    participant N as NotesController

    B->>A: POST /api/auth/login {email, password}
    A->>S: LoginAsync
    S->>I: FindByEmail, IsLockedOut, CheckPassword
    S->>I: reset failure count, sync Admin role
    S->>T: CreateAccessToken(sub, email, roles)
    S->>T: CreateRefreshToken → raw
    S->>DB: INSERT RefreshToken(hash(raw), family, expires)
    A-->>B: { accessToken (15 min), refreshToken (7 d), user }

    B->>N: GET /api/notes  Authorization: Bearer <access>
    N->>N: JwtBearer validates signature, issuer, audience, expiry
    N->>N: HttpContextCurrentUser.UserId = "sub"
    N->>DB: SELECT … WHERE OwnerUserId = @sub
    N-->>B: notes

    Note over B: 15 minutes later: 401
    B->>A: POST /api/auth/refresh {refreshToken}
    A->>S: RefreshAsync: find by hash, check revoked/expired, rotate
    A-->>B: new access + new refresh (old one revoked)
```

## From token to user id

```csharp
// StudyApp.Api/Identity/HttpContextCurrentUser.cs
public sealed class HttpContextCurrentUser : ICurrentUser
{
    // MapInboundClaims is false in Program.cs, so the JWT claim is the raw "sub",
    // not the long ClaimTypes.NameIdentifier URI it would otherwise become
    private const string SubjectClaim = "sub";

    private readonly IHttpContextAccessor _accessor;
    public HttpContextCurrentUser(IHttpContextAccessor accessor) => _accessor = accessor;

    public Guid? UserId
    {
        get
        {
            var raw = _accessor.HttpContext?.User.FindFirstValue(SubjectClaim);
            return Guid.TryParse(raw, out var id) ? id : null;
        }
    }

    public bool IsAuthenticated => UserId is not null;

    public bool IsSystemContext => _accessor.HttpContext is null;
}
```

- `HttpContext.User` was populated by the JWT bearer middleware **only if** the token's signature,
  issuer, audience and lifetime all validated.
- `UserId` parses `sub` as a `Guid`. Anything malformed becomes `null`.
- `IsSystemContext` is `true` only when there's **no HTTP request** (the background worker).

`ICurrentUser` is injected into `AppDbContext` (ownership filters and stamping) and
`AuthController` (`/me`, `change-password`, `logout-all`).

## Secure-by-default checklist

| Rule | How it's enforced |
|---|---|
| Every endpoint needs a token | `FallbackPolicy = RequireAuthenticatedUser()`. Anonymous endpoints are explicit `[AllowAnonymous]` |
| Admin endpoints | `[Authorize(Roles = Roles.Admin)]` on `AiSettingsController` and `POST /api/indexing/reindex` |
| Expired means expired | `ClockSkew = TimeSpan.Zero` |
| No user enumeration | Login failures are all "Invalid email or password". Forgot-password and resend always return 202. Register with confirmation on answers identically for new and existing emails |
| No secrets in the DB | Refresh tokens stored only as SHA-256 hashes |
| Stolen refresh token | Reuse of a rotated token revokes the whole family |
| Password change/reset | Revokes **all** the user's refresh tokens |
| Brute force | 10 logins/min/IP, 5 failures lock the account for 15 min |
| Admin hijack by early registration | Admin role requires a **confirmed** email |

## What's not covered (yet)

- **Access tokens can't be revoked** before they expire (≤ 15 min). Logout revokes the refresh
  token, but an already-issued access token works until expiry. That's the standard JWT trade-off.
- **The Angular client has no auth yet.** It sends no token, so every call is now 401.
  [Adding authentication](../../angular/adding-authentication/) shows the client side.
- **No HTTPS redirection / HSTS** in the pipeline. TLS is expected at the reverse proxy.
- **CORS origin is hard-coded** to `http://localhost:4200`.

## Pages in this chapter

- [Tokens: TokenService & JWT validation](../tokens/)
- [AuthService, line by line](../auth-service/)
- [Refresh-token rotation & reuse detection](../refresh-token-rotation/)
- [Rate limiting & proxies](../rate-limiting-and-proxies/)
- [Roles & email flows](../roles-and-email/)
