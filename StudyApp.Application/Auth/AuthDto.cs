namespace StudyApp.Application.Auth;

public record RegisterRequest(string Email, string Password, string? DisplayName, string? InviteToken = null);
public record LoginRequest(string Email, string Password);
public record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public record RefreshRequest(string RefreshToken);
public record LogoutRequest(string RefreshToken);

public record ForgotPasswordRequest(string Email);
public record ResetPasswordRequest(string Email, string Token, string NewPassword);
public record ConfirmEmailRequest(Guid UserId, string Token);
public record ResendConfirmationRequest(string Email);

public record UserDto(Guid Id, string Email, string? DisplayName, bool EmailConfirmed, IReadOnlyList<string> Roles);

public record AuthTokenDto(
    string AccessToken,
    DateTime ExpiresAtUtc,
    string RefreshToken,
    DateTime RefreshTokenExpiresAtUtc,
    UserDto User);

// Tokens is null when Auth:RequireConfirmedEmail is on: the user must confirm before logging in
public record RegisterResult(AuthTokenDto? Tokens);

public enum RegistrationMode
{
    Open,
    InviteOnly,
    Setup, // invite-only, and an address in Auth:AdminEmails has no account yet
    Closed
}

public record RegistrationDto(RegistrationMode Mode);

public enum LoginFailure
{
    InvalidCredentials, // wrong email, wrong password and locked out all look the same on purpose
    EmailNotConfirmed   // only reported after the password was verified, so it reveals nothing
}

public record LoginResult(AuthTokenDto? Tokens, LoginFailure? Failure)
{
    public static LoginResult Ok(AuthTokenDto tokens) => new(tokens, null);
    public static LoginResult Fail(LoginFailure failure) => new(null, failure);
}
