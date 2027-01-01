---
title: "Authentication & authorization concepts"
description: "Authentication vs authorization, JWT bearer tokens, claims, [Authorize] and [AllowAnonymous], roles, and why the current user's id drives data access — the vocabulary needed for StudyApp's auth chapter."
sidebar:
  order: 4
---

## Two different questions

| | Authentication | Authorization |
|---|---|---|
| Asks | **Who are you?** | **Are you allowed to do this?** |
| Fails with | `401 Unauthorized` | `403 Forbidden` |
| ASP.NET Core | `UseAuthentication()` | `UseAuthorization()`, `[Authorize]` |

## Tokens instead of sessions

APIs used by browser apps and mobile clients usually authenticate with a **bearer token**:

1. The client logs in (`POST /api/auth/login` with email and password).
2. The server checks the password and returns a signed **access token** (a JWT).
3. The client sends it on every request: `Authorization: Bearer eyJhbGciOi…`.
4. The server verifies the signature and expiry. No database lookup is needed.

A **JWT** (JSON Web Token) is three base64 parts, `header.payload.signature`. The payload holds
**claims** such as `"sub": "<user id>"`, `"email"`, `"role": "Admin"` and `"exp"` (expiry). Anyone
can *read* it, but only the server's secret key can *sign* it, so it can't be forged or edited.

Because a stolen token works until it expires, access tokens are **short-lived** (StudyApp: 15
minutes), and a longer-lived **refresh token** gets new ones.

## Protecting endpoints

```csharp
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(/* key, issuer… */);
builder.Services.AddAuthorization();

[Authorize]                                   // must be logged in
[ApiController, Route("api/notes")]
public class NotesController : ControllerBase { }

[Authorize(Roles = "Admin")]                  // must be logged in AND have the Admin role
public class AiSettingsController : ControllerBase { }

[AllowAnonymous]                              // explicitly public
[HttpPost("login")]
public IActionResult Login(LoginRequest r) { /* ... */ }
```

A **fallback policy** can require authentication **everywhere by default**, so a forgotten
`[Authorize]` fails safe:

```csharp
builder.Services.AddAuthorization(o =>
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
```

## Who is calling?

After authentication, `HttpContext.User` holds the claims:

```csharp
[HttpGet("me")]
public IActionResult Me()
{
    var userId = User.FindFirstValue("sub");            // the user id claim
    var isAdmin = User.IsInRole("Admin");
    return Ok(new { userId, isAdmin });
}
```

In layered apps, a small service (`ICurrentUser`) exposes this id to the rest of the code, so the
**database layer can return only the current user's rows**. That's how one user never sees
another user's notes.

## Passwords

Never store passwords. Store a slow, salted **hash** (ASP.NET Core **Identity** does this for you,
along with lockout after repeated failures, email confirmation and password-reset tokens).

:::tip[Where StudyApp uses this]
Chapter 8 of the StudyApp docs builds on exactly these ideas:
[Authentication overview](/doc/studyapp/latest/auth/overview/),
[Tokens](/doc/studyapp/latest/auth/tokens/),
[Refresh-token rotation](/doc/studyapp/latest/auth/refresh-token-rotation/), and
[per-user ownership](/doc/studyapp/latest/data/appdbcontext-and-ownership/).
:::

## Exercises

1. Paste a JWT from <https://jwt.io>'s example into the debugger and identify the `sub` and `exp`
   claims. What does `exp` represent?
2. Which status code should each case return: no token / expired token / valid token but not admin
   / admin, but the note doesn't exist?
3. Why is a fallback "require authenticated user" policy safer than putting `[Authorize]` on each
   controller?

<details>
<summary>Solutions</summary>

1. `exp` is the expiry time in **Unix seconds** (seconds since 1970-01-01 UTC).
2. 401 · 401 · 403 · 404.
3. With the fallback policy, a **new** controller is protected even if someone forgets the
   attribute. The mistake fails closed (401) instead of open (data leak).

</details>
