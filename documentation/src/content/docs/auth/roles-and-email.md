---
title: "Roles & email flows"
description: "Config-driven admin role sync, why it requires a confirmed email, the IEmailSender implementations, and the confirmation/reset link format."
sidebar:
  order: 6
---

## The Admin role

```csharp
// StudyApp.Application/Auth/Roles.cs
public static class Roles
{
    // manages instance-wide state: AI provider settings (including API keys) and full reindexing
    public const string Admin = "Admin";
}
```

Admin-only endpoints:

| Endpoint | Why |
|---|---|
| `GET/PUT /api/ai/settings`, `POST /api/ai/test` | Instance-wide provider config **including API keys** |
| `POST /api/indexing/reindex` | Touches every user's sources (ownership filter suspended) |

### Config is the source of truth

```csharp
// "Auth" section
public class AuthOptions
{
    public List<string> AdminEmails { get; set; } = new();
    public bool RequireConfirmedEmail { get; set; }
    public string FrontendBaseUrl { get; set; } = "http://localhost:4200";
}
```

```csharp
// Auth:AdminEmails is the source of truth, applied in both directions on every login.
// Requires a confirmed email: otherwise anyone could claim admin by registering the
// configured address before its real owner does.
private async Task SyncAdminRoleAsync(AppUser user)
{
    var listed = _options.AdminEmails.Any(e => string.Equals(e.Trim(), user.Email, StringComparison.OrdinalIgnoreCase));
    var shouldBeAdmin = listed && user.EmailConfirmed;
    var isAdmin = await _users.IsInRoleAsync(user, Roles.Admin);

    if (shouldBeAdmin == isAdmin) return;

    if (shouldBeAdmin)
    {
        if (!await _roles.RoleExistsAsync(Roles.Admin))
            await _roles.CreateAsync(new IdentityRole<Guid>(Roles.Admin) { Id = Guid.NewGuid() });
        await _users.AddToRoleAsync(user, Roles.Admin);
    }
    else
    {
        await _users.RemoveFromRoleAsync(user, Roles.Admin);
    }
}
```

- **Both directions**: listed and confirmed → granted; otherwise → removed. Deleting an email
  from config demotes that user at their next login.
- **The confirmed-email requirement closes a takeover**: if `admin@company.com` is configured but
  nobody has registered it yet, an attacker could register it first. Without confirmation they
  never control the mailbox, so they never become admin.
- The role is **created lazily** the first time it's needed. There's no seeding step.
- Setting it: `Auth__AdminEmails__0=you@example.com` (docker-compose reads `ADMIN_EMAIL` from `.env`).

## Email senders

```csharp
public interface IEmailSender
{
    Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct = default);
}
```

Chosen at startup in `Program.cs`: `Email:Host` set → `SmtpEmailSender`, else `LoggingEmailSender`.

### `LoggingEmailSender`

```csharp
// In Development the full body (with its confirmation or reset link) goes to the log so the
// flows can be exercised locally. Elsewhere only the fact that an email was dropped is logged —
// the links are credentials and must not reach logs.
public Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct = default)
{
    if (_logBody)   // environment.IsDevelopment()
        _logger.LogInformation("Email (not sent, no SMTP configured) to {To}: {Subject}\n{Body}", to, subject, htmlBody);
    else
        _logger.LogWarning("Email to {To} ({Subject}) was dropped: no SMTP host configured (Email:Host)", to, subject);
    return Task.CompletedTask;
}
```

**Reset and confirmation links are bearer credentials.** Anyone holding one can reset the
password. Logging them in production would put them in SigNoz for anyone with log access.

Local flow: register → look in the API console (or `docker logs studyapp-api`) for the
confirmation link → open it in the browser.

### `SmtpEmailSender`

```csharp
public async Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct = default)
{
    using var message = new MailMessage(_options.From, to, subject, htmlBody) { IsBodyHtml = true };
    using var client = new SmtpClient(_options.Host, _options.Port) { EnableSsl = _options.UseSsl };

    if (!string.IsNullOrEmpty(_options.Username))
        client.Credentials = new NetworkCredential(_options.Username, _options.Password);

    await client.SendMailAsync(message, ct);
}
```

`System.Net.Mail.SmtpClient` works for simple SMTP (Mailpit, a relay, Gmail with an app
password). Microsoft recommends **MailKit** for new code, since `SmtpClient` lacks some modern
protocols. The interface makes swapping a single class.

:::caution[Email failure breaks registration]
`RegisterAsync` awaits `SendConfirmationEmailAsync` **after** the user is created. If SMTP fails,
the exception propagates (500), but the account already exists, so a retry hits "already exists".
Sending email through a background queue (like indexing) or catching and logging the failure
would decouple the two.
:::

## Link format

| Flow | Link (Angular route) | Then the client calls |
|---|---|---|
| Confirm email | `{FrontendBaseUrl}/confirm-email?userId=…&token=…` | `POST /api/auth/confirm-email { userId, token }` |
| Reset password | `{FrontendBaseUrl}/reset-password?email=…&token=…` | `POST /api/auth/reset-password { email, token, newPassword }` |
| Account exists | `{FrontendBaseUrl}/forgot-password?email=…` | `POST /api/auth/forgot-password { email }` |

Tokens are Identity tokens wrapped in **base64url** and the query values are `Uri.EscapeDataString`-ed.
These routes don't exist in the Angular app yet. See
[Adding authentication](../../angular/adding-authentication/).
