namespace StudyApp.Infrastructure.Email;

// "Email" section. Leave Host empty to use LoggingEmailSender instead of SMTP.
public class EmailOptions
{
    public const string SectionName = "Email";

    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public bool UseSsl { get; set; } = true;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "no-reply@studyapp.local";
}
