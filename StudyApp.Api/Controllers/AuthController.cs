// StudyApp.Api/Controllers/AuthController.cs
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StudyApp.Application.Auth;

namespace StudyApp.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController : ApiControllerBase
{
    // answers that must look identical whether or not the email exists
    private const string CheckYourEmail = "If that email can receive messages, instructions are on their way.";

    private readonly IAuthService _auth;
    private readonly ICurrentUser _currentUser;

    public AuthController(IAuthService auth, ICurrentUser currentUser)
    {
        _auth = auth;
        _currentUser = currentUser;
    }

    // lets the sign-up page show the right thing before anyone fills in the form
    [AllowAnonymous]
    [HttpGet("registration")]
    public async Task<IActionResult> Registration(CancellationToken ct) =>
        Success(new RegistrationDto(await _auth.GetRegistrationModeAsync(ct)));

    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Account)]
    [HttpPost("register")]
    public async Task<IActionResult> Register(RegisterRequest request)
    {
        try
        {
            var result = await _auth.RegisterAsync(request);
            return result.Tokens is { } tokens
                ? Success(tokens, 201)
                : Success(new { message = "Check your email to confirm your account before signing in." }, 202);
        }
        catch (InvalidOperationException ex)
        {
            return Fail(400, ex.Message);
        }
    }

    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Login)]
    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        var result = await _auth.LoginAsync(request);
        return result switch
        {
            { Tokens: { } tokens } => Success(tokens),
            { Failure: LoginFailure.EmailNotConfirmed } => Fail(403, "Confirm your email address before signing in."),
            _ => Fail(401, "Invalid email or password.")
        };
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> Me()
    {
        if (_currentUser.UserId is not { } userId)
            return Fail(401, "Invalid token subject.");

        var user = await _auth.GetUserAsync(userId);
        return user is null ? Fail(404, "User not found.") : Success(user);
    }

    [Authorize]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request)
    {
        if (_currentUser.UserId is not { } userId)
            return Fail(401, "Invalid token subject.");

        var changed = await _auth.ChangePasswordAsync(userId, request);
        return changed
            ? Success<object?>(null, 204)
            : Fail(400, "Current password is incorrect or the new password is not allowed.");
    }

    [AllowAnonymous]
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh(RefreshRequest request)
    {
        var result = await _auth.RefreshAsync(request);
        return result is null
            ? Fail(401, "Refresh token is invalid, expired or already used.")
            : Success(result);
    }

    // anonymous on purpose: an expired access token must not stop a client from
    // logging out, and the refresh token itself is the proof of ownership
    [AllowAnonymous]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(LogoutRequest request)
    {
        await _auth.LogoutAsync(request);
        return Success<object?>(null, 204);
    }

    [Authorize]
    [HttpPost("logout-all")]
    public async Task<IActionResult> LogoutAll()
    {
        if (_currentUser.UserId is not { } userId)
            return Fail(401, "Invalid token subject.");

        await _auth.LogoutAllAsync(userId);
        return Success<object?>(null, 204);
    }

    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Account)]
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request)
    {
        await _auth.RequestPasswordResetAsync(request);
        return Success(new { message = CheckYourEmail }, 202);
    }

    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Account)]
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request)
    {
        var reset = await _auth.ResetPasswordAsync(request);
        return reset
            ? Success<object?>(null, 204)
            : Fail(400, "The reset link is invalid or has expired, or the new password does not meet the requirements.");
    }

    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Account)]
    [HttpPost("confirm-email")]
    public async Task<IActionResult> ConfirmEmail(ConfirmEmailRequest request)
    {
        var confirmed = await _auth.ConfirmEmailAsync(request);
        return confirmed
            ? Success<object?>(null, 204)
            : Fail(400, "The confirmation link is invalid or has expired.");
    }

    // anonymous: with Auth:RequireConfirmedEmail on, an unconfirmed user cannot log in to ask
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Account)]
    [HttpPost("resend-confirmation")]
    public async Task<IActionResult> ResendConfirmation(ResendConfirmationRequest request)
    {
        await _auth.ResendConfirmationAsync(request);
        return Success(new { message = CheckYourEmail }, 202);
    }
}
