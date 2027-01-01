using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudyApp.Application.Auth;
using StudyApp.Application.Common;
using StudyApp.Application.Repositories;
using StudyApp.Infrastructure.Identity;
using StudyApp.Infrastructure.Persistence;

namespace StudyApp.Tests;

// Real UserManager (InMemory store, same password/lockout policy as the app) + real TokenService;
// only the refresh-token repository is faked.
public sealed class AuthServiceTests : IDisposable
{
    private const string Password = "CorrectHorse42";
    private const string Email = "alice@example.com";

    private readonly ServiceProvider _provider;
    private readonly IServiceScope _scope;
    private readonly AuthOptions _options = new() { InviteOnly = false };

    private readonly FakeRefreshTokenRepository _refreshTokens = new();
    private readonly CapturingEmailSender _email = new();

    public AuthServiceTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddSingleton<ICurrentUser>(TestCurrentUser.System());

        var dbName = Guid.NewGuid().ToString();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddIdentityCore<AppUser>(IdentitySetup.ConfigureOptions)
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders();

        services.AddSingleton(new JwtOptions { SigningKey = new string('k', 48) });
        services.AddScoped<ITokenService, TokenService>();
        services.AddSingleton<IRefreshTokenRepository>(_refreshTokens);
        services.AddSingleton<IEmailSender>(_email);
        services.AddSingleton(_options);
        services.AddScoped<IInviteService, InviteService>();
        services.AddScoped<AuthService>();

        _provider = services.BuildServiceProvider();
        _scope = _provider.CreateScope();
    }

    public void Dispose()
    {
        _scope.Dispose();
        _provider.Dispose();
    }

    private AuthService Auth => _scope.ServiceProvider.GetRequiredService<AuthService>();

    private Task<RegisterResult> RegisterAsync(string email = Email) =>
        Auth.RegisterAsync(new RegisterRequest(email, Password, null));

    private Task<LoginResult> LoginAsync(string password = Password) =>
        Auth.LoginAsync(new LoginRequest(Email, password));

    private async Task ConfirmFromLatestEmailAsync()
    {
        var (path, query) = _email.Sent.Last(e => e.Subject.Contains("Confirm")).Link();
        Assert.Equal("/confirm-email", path);
        Assert.True(await Auth.ConfirmEmailAsync(new ConfirmEmailRequest(Guid.Parse(query["userId"]), query["token"])));
    }

    // ── register ────────────────────────────────────────────────────────

    [Fact]
    public async Task Register_returns_tokens_and_sends_a_confirmation_email()
    {
        var result = await RegisterAsync();

        Assert.NotNull(result.Tokens);
        Assert.False(result.Tokens.User.EmailConfirmed);
        Assert.Empty(result.Tokens.User.Roles);
        Assert.Single(_email.Sent, e => e.To == Email && e.Subject.Contains("Confirm"));
    }

    [Fact]
    public async Task Register_rejects_a_duplicate_email_when_confirmation_is_optional()
    {
        await RegisterAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => RegisterAsync());
    }

    [Fact]
    public async Task Register_rejects_a_weak_password()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Auth.RegisterAsync(new RegisterRequest(Email, "short", null)));
    }

    [Fact]
    public async Task With_confirmation_required_register_looks_the_same_for_new_and_existing_emails()
    {
        _options.RequireConfirmedEmail = true;

        var first = await RegisterAsync();
        var duplicate = await RegisterAsync();

        Assert.Null(first.Tokens);
        Assert.Null(duplicate.Tokens);

        // a weak password is rejected for an existing email too, so that cannot tell them apart either
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Auth.RegisterAsync(new RegisterRequest(Email, "short", null)));
    }

    // ── login & lockout ─────────────────────────────────────────────────

    [Fact]
    public async Task With_confirmation_required_login_waits_for_the_email_to_be_confirmed()
    {
        _options.RequireConfirmedEmail = true;
        await RegisterAsync();

        Assert.Equal(LoginFailure.InvalidCredentials, (await LoginAsync("WrongPassword1")).Failure);
        Assert.Equal(LoginFailure.EmailNotConfirmed, (await LoginAsync()).Failure);

        await ConfirmFromLatestEmailAsync();

        Assert.NotNull((await LoginAsync()).Tokens);
    }

    [Fact]
    public async Task Five_consecutive_failures_lock_the_account()
    {
        await RegisterAsync();
        for (var i = 0; i < 5; i++) await LoginAsync("WrongPassword1");

        Assert.Equal(LoginFailure.InvalidCredentials, (await LoginAsync()).Failure);
    }

    [Fact]
    public async Task A_successful_login_resets_the_failure_count()
    {
        await RegisterAsync();

        for (var i = 0; i < 4; i++) await LoginAsync("WrongPassword1");
        Assert.NotNull((await LoginAsync()).Tokens);

        for (var i = 0; i < 4; i++) await LoginAsync("WrongPassword1");
        Assert.NotNull((await LoginAsync()).Tokens); // would be locked out without the reset
    }

    // ── refresh rotation ────────────────────────────────────────────────

    [Fact]
    public async Task Refresh_rotates_and_a_replayed_token_revokes_the_whole_family()
    {
        var first = (await RegisterAsync()).Tokens!;

        var second = await Auth.RefreshAsync(new RefreshRequest(first.RefreshToken));
        Assert.NotNull(second);
        Assert.NotEqual(first.RefreshToken, second.RefreshToken);

        // replay of the rotated token: rejected, and the fresh token dies with it
        Assert.Null(await Auth.RefreshAsync(new RefreshRequest(first.RefreshToken)));
        Assert.Null(await Auth.RefreshAsync(new RefreshRequest(second.RefreshToken)));
        Assert.All(_refreshTokens.Tokens, t => Assert.NotNull(t.RevokedAtUtc));
    }

    [Fact]
    public async Task Losing_a_concurrent_rotation_is_treated_as_reuse()
    {
        var tokens = (await RegisterAsync()).Tokens!;
        _refreshTokens.LoseNextRotation = true;

        Assert.Null(await Auth.RefreshAsync(new RefreshRequest(tokens.RefreshToken)));
        Assert.All(_refreshTokens.Tokens, t => Assert.Equal("reuse-detected", t.RevocationReason));
    }

    [Fact]
    public async Task Logout_revokes_only_that_devices_family()
    {
        await RegisterAsync();
        var laptop = (await LoginAsync()).Tokens!;
        var phone = (await LoginAsync()).Tokens!;

        await Auth.LogoutAsync(new LogoutRequest(laptop.RefreshToken));

        Assert.Null(await Auth.RefreshAsync(new RefreshRequest(laptop.RefreshToken)));
        Assert.NotNull(await Auth.RefreshAsync(new RefreshRequest(phone.RefreshToken)));
    }

    // ── admin role ──────────────────────────────────────────────────────

    [Fact]
    public async Task Admin_role_requires_a_listed_and_confirmed_email()
    {
        _options.AdminEmails.Add(Email.ToUpperInvariant()); // matching is case-insensitive
        await RegisterAsync();

        // listed but unconfirmed: someone could have registered the address first
        Assert.DoesNotContain(Roles.Admin, (await LoginAsync()).Tokens!.User.Roles);

        await ConfirmFromLatestEmailAsync();
        var tokens = (await LoginAsync()).Tokens!;

        Assert.Contains(Roles.Admin, tokens.User.Roles);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(tokens.AccessToken);
        Assert.Contains(jwt.Claims, c => c.Type == TokenService.RoleClaim && c.Value == Roles.Admin);

        // removing the email from config demotes on the next login
        _options.AdminEmails.Clear();
        Assert.DoesNotContain(Roles.Admin, (await LoginAsync()).Tokens!.User.Roles);
    }

    // ── password reset ──────────────────────────────────────────────────

    [Fact]
    public async Task Password_reset_changes_the_password_and_ends_existing_sessions()
    {
        var session = (await RegisterAsync()).Tokens!;

        await Auth.RequestPasswordResetAsync(new ForgotPasswordRequest(Email));
        var (path, query) = _email.Sent.Single(e => e.Subject.Contains("Reset")).Link();
        Assert.Equal("/reset-password", path);

        const string newPassword = "BatteryStaple99";
        Assert.True(await Auth.ResetPasswordAsync(new ResetPasswordRequest(query["email"], query["token"], newPassword)));

        Assert.Null(await Auth.RefreshAsync(new RefreshRequest(session.RefreshToken)));
        Assert.Equal(LoginFailure.InvalidCredentials, (await LoginAsync()).Failure);
        Assert.NotNull((await LoginAsync(newPassword)).Tokens);

        // the link is single-use: the reset rotated the security stamp
        Assert.False(await Auth.ResetPasswordAsync(new ResetPasswordRequest(query["email"], query["token"], "AnotherOne123")));
    }

    [Fact]
    public async Task Password_reset_lifts_a_lockout()
    {
        await RegisterAsync();
        for (var i = 0; i < 5; i++) await LoginAsync("WrongPassword1");

        await Auth.RequestPasswordResetAsync(new ForgotPasswordRequest(Email));
        var (_, query) = _email.Sent.Single(e => e.Subject.Contains("Reset")).Link();
        Assert.True(await Auth.ResetPasswordAsync(new ResetPasswordRequest(Email, query["token"], "BatteryStaple99")));

        Assert.NotNull((await LoginAsync("BatteryStaple99")).Tokens);
    }

    [Fact]
    public async Task Forgot_password_for_an_unknown_email_sends_nothing()
    {
        await Auth.RequestPasswordResetAsync(new ForgotPasswordRequest("nobody@example.com"));
        Assert.Empty(_email.Sent);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64url!!")]
    [InlineData("dGFtcGVyZWQ")] // valid base64url, wrong token
    public async Task Garbage_reset_tokens_are_rejected(string token)
    {
        await RegisterAsync();
        Assert.False(await Auth.ResetPasswordAsync(new ResetPasswordRequest(Email, token, "BatteryStaple99")));
    }

    [Fact]
    public async Task Registration_can_be_closed()
    {
        _options.AllowRegistration = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() => RegisterAsync());
        Assert.Empty(_email.Sent);
    }

    // ── invitations ─────────────────────────────────────────────────────

    private IInviteService Invites => _scope.ServiceProvider.GetRequiredService<IInviteService>();

    private Task<RegisterResult> RegisterWithAsync(string? token, string email = Email) =>
        Auth.RegisterAsync(new RegisterRequest(email, Password, null, token));

    private async Task<string> InviteAsync(string email = Email)
    {
        await Invites.CreateAsync(email, Guid.NewGuid());
        var (path, query) = _email.Sent.Last(e => e.Subject.Contains("invited")).Link();
        Assert.Equal("/register", path);
        return query["invite"];
    }

    [Fact]
    public async Task Invite_only_lets_the_invited_address_in_once()
    {
        _options.InviteOnly = true;
        var token = await InviteAsync("Alice@Example.com");

        await Assert.ThrowsAsync<InvalidOperationException>(() => RegisterWithAsync(null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RegisterWithAsync("made-up"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RegisterWithAsync(token, "mallory@example.com"));

        Assert.NotNull((await RegisterWithAsync(token)).Tokens);
        Assert.NotNull(Assert.Single(await Invites.ListAsync()).UsedAtUtc);
        Assert.False(await Invites.IsValidAsync(token, Email));
    }

    [Fact]
    public async Task Expired_replaced_and_deleted_invites_do_not_work()
    {
        _options.InviteOnly = true;
        var replaced = await InviteAsync();
        var current = await InviteAsync();
        Assert.False(await Invites.IsValidAsync(replaced, Email));
        Assert.True(await Invites.IsValidAsync(current, Email));

        var db = _scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Invites.SingleAsync();
        row.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        Assert.False(await Invites.IsValidAsync(current, Email));

        row.ExpiresAtUtc = DateTime.UtcNow.AddDays(1);
        await db.SaveChangesAsync();
        Assert.True(await Invites.DeleteAsync(row.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RegisterWithAsync(current));
    }

    [Fact]
    public async Task The_admin_address_can_sign_up_first_without_an_invite()
    {
        _options.InviteOnly = true;
        _options.AdminEmails.Add(Email);
        Assert.Equal(RegistrationMode.Setup, await Auth.GetRegistrationModeAsync());

        Assert.NotNull((await RegisterWithAsync(null)).Tokens);

        Assert.Equal(RegistrationMode.InviteOnly, await Auth.GetRegistrationModeAsync());
        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => RegisterWithAsync(null));
        Assert.Contains("invitation", again.Message); // not "already exists": that would reveal the admin address
    }

    [Fact]
    public async Task An_existing_account_cannot_be_invited()
    {
        await RegisterAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Invites.CreateAsync(Email, Guid.NewGuid()));
    }

    [Fact]
    public async Task Registration_survives_a_mail_outage()
    {
        _email.Fails = true;

        Assert.NotNull((await RegisterAsync()).Tokens);
    }
}
