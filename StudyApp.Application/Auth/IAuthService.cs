namespace StudyApp.Application.Auth;

public interface IAuthService
{
    Task<RegistrationMode> GetRegistrationModeAsync(CancellationToken ct = default);

    // throws InvalidOperationException for a missing or invalid invitation, a rejected password, or a duplicate email when
    // email confirmation is off (with it on, duplicates are answered like a fresh registration)
    Task<RegisterResult> RegisterAsync(RegisterRequest request, CancellationToken ct = default);

    Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken ct = default);

    // null = unknown, revoked, replayed or expired token
    Task<AuthTokenDto?> RefreshAsync(RefreshRequest request, CancellationToken ct = default);

    Task<UserDto?> GetUserAsync(Guid userId, CancellationToken ct = default);
    Task<bool> ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct = default);

    // idempotent: logging out an already-dead token is not an error
    Task LogoutAsync(LogoutRequest request, CancellationToken ct = default);
    Task LogoutAllAsync(Guid userId, CancellationToken ct = default);

    // never reveal whether the email exists: these always "succeed" from the caller's view
    Task RequestPasswordResetAsync(ForgotPasswordRequest request, CancellationToken ct = default);
    Task ResendConfirmationAsync(ResendConfirmationRequest request, CancellationToken ct = default);

    // false = invalid/expired token or a password the policy rejects
    Task<bool> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default);
    Task<bool> ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken ct = default);
}
