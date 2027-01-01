using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StudyApp.Application.Common;

namespace StudyApp.Infrastructure.Email;

// Used when no SMTP host is configured. In Development the full body (with its confirmation
// or reset link) goes to the log so the flows can be exercised locally. Elsewhere only the
// fact that an email was dropped is logged — the links are credentials and must not reach logs.
public sealed class LoggingEmailSender : IEmailSender
{
    private readonly ILogger<LoggingEmailSender> _logger;
    private readonly bool _logBody;

    public LoggingEmailSender(ILogger<LoggingEmailSender> logger, IHostEnvironment environment)
    {
        _logger = logger;
        _logBody = environment.IsDevelopment();
    }

    public Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct = default)
    {
        if (_logBody)
            _logger.LogInformation("Email (not sent, no SMTP configured) to {To}: {Subject}\n{Body}", to, subject, htmlBody);
        else
            _logger.LogWarning("Email to {To} ({Subject}) was dropped: no SMTP host configured (Email:Host)", to, subject);

        return Task.CompletedTask;
    }
}
