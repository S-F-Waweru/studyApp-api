namespace StudyApp.Application.Auth;

// "Auth" section of configuration
public class AuthOptions
{
    public const string SectionName = "Auth";

    // Config is the single source of truth for who is an admin: the role is granted on login
    // when the (confirmed) email is listed here and removed when it no longer is.
    public List<string> AdminEmails { get; set; } = new();

    // When true, login is refused until the email is confirmed and register stops returning
    // tokens (it answers 202 for new and existing emails alike, so it cannot be used to probe).
    public bool RequireConfirmedEmail { get; set; }

    // false closes sign-up: existing accounts keep working, register answers 400
    public bool AllowRegistration { get; set; } = true;

    // where the Angular app lives — confirmation and reset links point at its routes
    public string FrontendBaseUrl { get; set; } = "http://localhost:4200";
}
