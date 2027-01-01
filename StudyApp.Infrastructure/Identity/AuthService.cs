using System.Buffers.Text;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StudyApp.Application.Auth;
using StudyApp.Application.Common;
using StudyApp.Application.Repositories;
using StudyApp.Domain.Entities;

namespace StudyApp.Infrastructure.Identity;

public class AuthService : IAuthService
{
    private static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(7);

    // dead tokens are kept for a month so a late replay is still recognised as
    // reuse instead of looking like an unknown token, then they are deleted
    private static readonly TimeSpan RefreshTokenRetention = TimeSpan.FromDays(30);

    private readonly UserManager<AppUser> _users;
    private readonly RoleManager<IdentityRole<Guid>> _roles;
    private readonly ITokenService _tokens;
    private readonly IRefreshTokenRepository _refreshTokens;
    private readonly IInviteService _invites;
    private readonly IEmailSender _email;
    private readonly AuthOptions _options;
    private readonly ILogger<AuthService> _logger;

    public AuthService(UserManager<AppUser> users, RoleManager<IdentityRole<Guid>> roles, ITokenService tokens,
        IRefreshTokenRepository refreshTokens, IInviteService invites, IEmailSender email, AuthOptions options,
        ILogger<AuthService>? logger = null)
    {
        _users = users;
        _roles = roles;
        _tokens = tokens;
        _refreshTokens = refreshTokens;
        _invites = invites;
        _email = email;
        _options = options;
        _logger = logger ?? NullLogger<AuthService>.Instance;
    }

    public async Task<RegistrationMode> GetRegistrationModeAsync(CancellationToken ct = default)
    {
        if (!_options.AllowRegistration) return RegistrationMode.Closed;
        if (!_options.InviteOnly) return RegistrationMode.Open;

        foreach (var admin in _options.AdminEmails.Where(e => !string.IsNullOrWhiteSpace(e)))
            if (await _users.FindByEmailAsync(admin.Trim()) is null) return RegistrationMode.Setup;
        return RegistrationMode.InviteOnly;
    }

    public async Task<RegisterResult> RegisterAsync(RegisterRequest request, CancellationToken ct = default)
    {
        if (!_options.AllowRegistration)
            throw new InvalidOperationException("New accounts are closed right now.");

        var email = request.Email.Trim();

        if (_options.InviteOnly && !await MayRegisterAsync(email, request.InviteToken, ct))
            throw new InvalidOperationException("You need an invitation to create an account. Open the link you were sent, and use the same email address.");

        // validate the password before looking the email up: otherwise "weak password -> 400"
        // vs "existing email -> 202" would tell an attacker which emails are registered
        await EnsurePasswordAllowedAsync(email, request.Password);

        var existing = await _users.FindByEmailAsync(email);
        if (existing is not null)
        {
            // without email confirmation the caller gets tokens back, so there is no way to
            // answer a duplicate without saying so; the register rate limit bounds the probing
            if (!_options.RequireConfirmedEmail)
                throw new InvalidOperationException("An account with that email already exists.");

            // same 202 as a fresh registration; only the mailbox owner learns what happened
            if (existing.EmailConfirmed) await SendAccountExistsEmailAsync(existing, ct);
            else await SendConfirmationEmailAsync(existing, ct);
            return new RegisterResult(null);
        }

        var user = new AppUser
        {
            UserName = email,
            Email = email,
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName)
                ? email.Split('@')[0]
                : request.DisplayName.Trim()
        };

        var created = await _users.CreateAsync(user, request.Password);
        if (!created.Succeeded)
            throw new InvalidOperationException(string.Join(" ", created.Errors.Select(e => e.Description)));

        await _invites.MarkUsedAsync(email, ct);

        // sent even when confirmation is optional, so admins (who must be confirmed) can confirm
        await SendConfirmationEmailAsync(user, ct);

        if (_options.RequireConfirmedEmail) return new RegisterResult(null);

        return new RegisterResult(await IssueAsync(user, Guid.NewGuid(), ct));
    }

    public async Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        var user = await _users.FindByEmailAsync(request.Email.Trim());
        if (user is null) return LoginResult.Fail(LoginFailure.InvalidCredentials);

        // the Lockout.* values in Program.cs are inert on their own: CheckPasswordAsync
        // only compares hashes and never touches the counters, so both the check and
        // the bookkeeping have to happen here
        if (await _users.IsLockedOutAsync(user)) return LoginResult.Fail(LoginFailure.InvalidCredentials);

        if (!await _users.CheckPasswordAsync(user, request.Password))
        {
            await _users.AccessFailedAsync(user); // the fifth failure sets LockoutEnd
            return LoginResult.Fail(LoginFailure.InvalidCredentials);
        }

        // lockout is meant for *consecutive* failures - without this reset, five typos
        // spread over months would still lock the account
        if (await _users.GetAccessFailedCountAsync(user) > 0)
            await _users.ResetAccessFailedCountAsync(user);

        // only after the password checked out, so this cannot be used to probe accounts
        if (_options.RequireConfirmedEmail && !user.EmailConfirmed)
            return LoginResult.Fail(LoginFailure.EmailNotConfirmed);

        await SyncAdminRoleAsync(user);

        // a login is a new device: own family, so revoking it later cannot sign
        // the user out of their other devices
        return LoginResult.Ok(await IssueAsync(user, Guid.NewGuid(), ct));
    }

    public async Task<AuthTokenDto?> RefreshAsync(RefreshRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken)) return null;

        var stored = await _refreshTokens.GetByHashAsync(_tokens.HashRefreshToken(request.RefreshToken), ct);
        if (stored is null) return null;

        // a token that was already rotated is being replayed - either a thief or a
        // client that lost the response. Either way the entire chain is suspect.
        if (stored.RevokedAtUtc is not null)
        {
            await _refreshTokens.RevokeFamilyAsync(stored.FamilyId, "reuse-detected", ct);
            return null;
        }

        if (stored.ExpiresAtUtc <= DateTime.UtcNow) return null;

        var user = await _users.FindByIdAsync(stored.UserId.ToString());
        if (user is null) return null;

        var roles = await _users.GetRolesAsync(user);
        var (accessToken, accessExpires) = _tokens.CreateAccessToken(user.Id, user.Email!, roles);
        var (replacement, rawRefresh, refreshExpires) = NewRefreshToken(user.Id, stored.FamilyId);

        // two requests presenting the same token race here; only one may win the rotation.
        // The loser is treated exactly like a replay of an already-rotated token.
        if (!await _refreshTokens.RotateAsync(stored, replacement, ct))
        {
            await _refreshTokens.RevokeFamilyAsync(stored.FamilyId, "reuse-detected", ct);
            return null;
        }

        return new AuthTokenDto(accessToken, accessExpires, rawRefresh, refreshExpires, ToDto(user, roles));
    }

    public async Task<UserDto?> GetUserAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await _users.FindByIdAsync(userId.ToString());
        return user is null ? null : ToDto(user, await _users.GetRolesAsync(user));
    }

    public async Task<bool> ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct = default)
    {
        var user = await _users.FindByIdAsync(userId.ToString());
        if (user is null) return false;

        var result = await _users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded) return false;

        // a password change is the user saying "assume every existing session is suspect"
        await _refreshTokens.RevokeAllForUserAsync(userId, "password-changed", ct);
        return true;
    }

    public async Task LogoutAsync(LogoutRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken)) return;

        var stored = await _refreshTokens.GetByHashAsync(_tokens.HashRefreshToken(request.RefreshToken), ct);
        if (stored is null) return;

        // the family, not the single row: leaving siblings alive would let a slightly
        // stale copy of this device's token keep working after logout
        await _refreshTokens.RevokeFamilyAsync(stored.FamilyId, "logout", ct);
    }

    public Task LogoutAllAsync(Guid userId, CancellationToken ct = default) =>
        _refreshTokens.RevokeAllForUserAsync(userId, "logout-all", ct);

    public async Task RequestPasswordResetAsync(ForgotPasswordRequest request, CancellationToken ct = default)
    {
        var user = await _users.FindByEmailAsync(request.Email.Trim());
        if (user is null) return;

        // when confirmation is enforced, never mail a reset link to an address nobody verified
        if (_options.RequireConfirmedEmail && !user.EmailConfirmed) return;

        var token = EncodeToken(await _users.GeneratePasswordResetTokenAsync(user));
        var link = _options.FrontendLink("reset-password", ("email", user.Email!), ("token", token));

        await SendEmailAsync(user.Email!, "Reset your StudyApp password",
            "<p>Someone asked to reset the password for this StudyApp account.</p>" +
            $"<p><a href=\"{WebUtility.HtmlEncode(link)}\">Choose a new password</a></p>" +
            "<p>If that was not you, ignore this email. Your password has not changed.</p>", ct);
    }

    public async Task<bool> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default)
    {
        var user = await _users.FindByEmailAsync(request.Email.Trim());
        if (user is null || DecodeToken(request.Token) is not { } token) return false;

        // also rotates the security stamp, which invalidates any other outstanding reset link
        var result = await _users.ResetPasswordAsync(user, token, request.NewPassword);
        if (!result.Succeeded) return false;

        // same reasoning as change-password: every existing session is suspect
        await _refreshTokens.RevokeAllForUserAsync(user.Id, "password-reset", ct);

        // proving control of the mailbox is enough to lift a lockout caused by someone guessing
        await _users.ResetAccessFailedCountAsync(user);
        await _users.SetLockoutEndDateAsync(user, null);
        return true;
    }

    public async Task<bool> ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken ct = default)
    {
        var user = await _users.FindByIdAsync(request.UserId.ToString());
        if (user is null || DecodeToken(request.Token) is not { } token) return false;
        if (user.EmailConfirmed) return true; // a second click on the same link is not an error

        var result = await _users.ConfirmEmailAsync(user, token);
        return result.Succeeded;
    }

    public async Task ResendConfirmationAsync(ResendConfirmationRequest request, CancellationToken ct = default)
    {
        var user = await _users.FindByEmailAsync(request.Email.Trim());
        if (user is null || user.EmailConfirmed) return;

        await SendConfirmationEmailAsync(user, ct);
    }

    // the admin address is exempt only while it has no account, so the answer stays the same for everyone afterwards
    private async Task<bool> MayRegisterAsync(string email, string? inviteToken, CancellationToken ct) =>
        await _invites.IsValidAsync(inviteToken, email, ct)
        || (_options.IsAdminEmail(email) && await _users.FindByEmailAsync(email) is null);

    private async Task<AuthTokenDto> IssueAsync(AppUser user, Guid familyId, CancellationToken ct)
    {
        var roles = await _users.GetRolesAsync(user);
        var (accessToken, accessExpires) = _tokens.CreateAccessToken(user.Id, user.Email!, roles);
        var (record, rawRefresh, refreshExpires) = NewRefreshToken(user.Id, familyId);

        await _refreshTokens.AddAsync(record, ct);
        await _refreshTokens.PruneExpiredAsync(user.Id, DateTime.UtcNow - RefreshTokenRetention, ct);

        return new AuthTokenDto(accessToken, accessExpires, rawRefresh, refreshExpires, ToDto(user, roles));
    }

    // Auth:AdminEmails is the source of truth, applied in both directions on every login.
    // Requires a confirmed email: otherwise anyone could claim admin by registering the
    // configured address before its real owner does.
    private async Task SyncAdminRoleAsync(AppUser user)
    {
        var listed = _options.IsAdminEmail(user.Email);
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

    private async Task EnsurePasswordAllowedAsync(string email, string password)
    {
        var probe = new AppUser { UserName = email, Email = email };
        var errors = new List<string>();
        foreach (var validator in _users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(_users, probe, password);
            errors.AddRange(result.Errors.Select(e => e.Description));
        }

        if (errors.Count > 0)
            throw new InvalidOperationException(string.Join(" ", errors));
    }

    private async Task SendConfirmationEmailAsync(AppUser user, CancellationToken ct)
    {
        var token = EncodeToken(await _users.GenerateEmailConfirmationTokenAsync(user));
        var link = _options.FrontendLink("confirm-email", ("userId", user.Id.ToString()), ("token", token));

        await SendEmailAsync(user.Email!, "Confirm your StudyApp email",
            "<p>Confirm this address to finish setting up your StudyApp account.</p>" +
            $"<p><a href=\"{WebUtility.HtmlEncode(link)}\">Confirm email</a></p>", ct);
    }

    private Task SendAccountExistsEmailAsync(AppUser user, CancellationToken ct)
    {
        var link = _options.FrontendLink("forgot-password", ("email", user.Email!));
        return SendEmailAsync(user.Email!, "You already have a StudyApp account",
            "<p>Someone tried to create a StudyApp account with this email, but one already exists.</p>" +
            $"<p>If it was you and you forgot your password, <a href=\"{WebUtility.HtmlEncode(link)}\">reset it here</a>.</p>", ct);
    }

    // A mail outage must not turn a successful registration into a 500, and on the reset endpoint
    // an error for known addresses only would reveal which emails have accounts.
    private async Task SendEmailAsync(string to, string subject, string htmlBody, CancellationToken ct)
    {
        try
        {
            await _email.SendAsync(to, subject, htmlBody, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not send the email \"{Subject}\"", subject);
        }
    }

    // Identity tokens contain '+', '/' and '='; base64url keeps them intact through URLs and routers
    private static string EncodeToken(string token) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(token));

    private static string? DecodeToken(string? encoded)
    {
        if (string.IsNullOrWhiteSpace(encoded)) return null;
        try
        {
            return Encoding.UTF8.GetString(Base64Url.DecodeFromChars(encoded));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private (RefreshToken Record, string Raw, DateTime ExpiresAtUtc) NewRefreshToken(Guid userId, Guid familyId)
    {
        var raw = _tokens.CreateRefreshToken();
        var expires = DateTime.UtcNow.Add(RefreshTokenLifetime);

        var record = new RefreshToken
        {
            UserId = userId,
            FamilyId = familyId,
            TokenHash = _tokens.HashRefreshToken(raw),
            ExpiresAtUtc = expires
        };

        return (record, raw, expires);
    }

    private static UserDto ToDto(AppUser user, IEnumerable<string> roles) =>
        new(user.Id, user.Email ?? string.Empty, user.DisplayName, user.EmailConfirmed, roles.ToList());
}
