namespace StudyApp.Api;

public static class RateLimitPolicies
{
    // password guessing — per IP, alongside Identity's per-account lockout
    public const string Login = "login";

    // register / forgot-password / reset / confirm / resend: each one either probes for accounts
    // or sends an email, so it gets a tighter budget than login
    public const string Account = "account";
}
