---
title: "Rate limiting & reverse proxies"
description: "The two independent brute-force defences (per-IP fixed window, per-account lockout), the 429 envelope, and why X-Forwarded-For must only be trusted from known proxies."
sidebar:
  order: 5
---

## Two counters, two threats

| Defence | Counts | Stops |
|---|---|---|
| **Rate limit** (`RateLimitPolicies.Login`) | requests per **IP** per minute | One machine trying many passwords across many accounts (credential stuffing) |
| **Lockout** (Identity) | consecutive failures per **account** | Many machines trying many passwords on one account |

Each covers the other's blind spot.

## Policies

```csharp
// StudyApp.Api/RateLimitPolicies.cs
public static class RateLimitPolicies
{
    // password guessing — per IP, alongside Identity's per-account lockout
    public const string Login = "login";

    // register / forgot-password / reset / confirm / resend: each one either probes for accounts
    // or sends an email, so it gets a tighter budget than login
    public const string Account = "account";
}
```

| Policy | Default | Config | Applied to |
|---|---|---|---|
| `login` | 10 / min / IP | `RateLimit:LoginPerMinute` | `POST /api/auth/login` |
| `account` | 5 / min / IP | `RateLimit:AccountPerMinute` | register, forgot-password, reset-password, confirm-email, resend-confirmation |

Applied per action:

```csharp
[AllowAnonymous]
[EnableRateLimiting(RateLimitPolicies.Login)]
[HttpPost("login")]
public async Task<IActionResult> Login(LoginRequest request) { ... }
```

The policy definition (from [Program.cs](../../architecture/program-cs/#9-rate-limiting)):

```csharp
options.AddPolicy(RateLimitPolicies.Login, context =>
    RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("RateLimit:LoginPerMinute", 10),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
```

- **Partitioned**: one independent limiter per partition key (the client IP). The factory runs
  once per new key.
- **Fixed window**: counters reset at each one-minute boundary. Simple and cheap. A burst can hit
  2× the limit across a boundary. A sliding window or token bucket smooths that.
- `QueueLimit = 0`: reject immediately, don't hold the request.
- **In memory, per instance**: two API replicas mean two independent sets of counters.

Rejected requests get the envelope (so the client can show the message):

```json
{ "isSuccess": false, "statusCode": 429, "data": null, "message": "Too many attempts. Try again in a minute.", "errors": null }
```

docker-compose raises the limits (60 and 20) because, with Docker port publishing, every request
appears to come from the same gateway IP. See below.

## The proxy problem

Behind nginx, Traefik, Caddy or a cloud load balancer, the TCP peer of every request is **the
proxy**. `RemoteIpAddress` is then the same for everyone, and **one bucket is shared by all
users**: ten failed logins anywhere lock out logins everywhere for a minute.

Proxies pass the real client in `X-Forwarded-For`. But any client can **send** that header
itself, so trusting it blindly lets an attacker rotate fake IPs and bypass the limit.

```csharp
var knownProxies = builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [];
var knownNetworks = builder.Configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [];
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    if (knownProxies.Length == 0 && knownNetworks.Length == 0) return;   // trust nothing by default

    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (var proxy in knownProxies) options.KnownProxies.Add(IPAddress.Parse(proxy));
    foreach (var network in knownNetworks) options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
});
// ...
app.UseForwardedHeaders();   // first in the pipeline
```

`UseForwardedHeaders` rewrites `RemoteIpAddress` (and the scheme) from the headers **only when the
immediate peer is a known proxy or inside a known network**. It must run first, so the rate
limiter, logs and anything else see the corrected value.

Example `appsettings.Production.json` behind a proxy on the Docker network:

```json
{
  "ForwardedHeaders": {
    "KnownProxies": [ "10.0.0.5" ],
    "KnownNetworks": [ "172.18.0.0/16" ]
  }
}
```

## Lockout settings

```csharp
// StudyApp.Infrastructure/Identity/IdentitySetup.cs
options.Lockout.AllowedForNewUsers = true;
options.Lockout.MaxFailedAccessAttempts = 5;
options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
```

Enforced manually in `AuthService.LoginAsync` (because `CheckPasswordAsync` ignores lockout),
reset on success and lifted by a password reset. See
[AuthService](../auth-service/#loginasync).

:::caution[Lockout as denial of service]
Anyone who knows your email can lock your account for 15 minutes with five wrong passwords, and
keep it locked. The per-IP limit slows this down, and a password reset lifts it. That's the
standard trade-off of account lockout. Some systems use progressive delays or CAPTCHAs instead.
:::
