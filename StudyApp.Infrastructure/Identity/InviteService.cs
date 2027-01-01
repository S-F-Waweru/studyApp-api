using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StudyApp.Application.Auth;
using StudyApp.Application.Common;
using StudyApp.Domain.Entities;
using StudyApp.Infrastructure.Persistence;

namespace StudyApp.Infrastructure.Identity;

public class InviteService(AppDbContext db, UserManager<AppUser> users, ITokenService tokens, IEmailSender email,
    AuthOptions options, ILogger<InviteService> logger) : IInviteService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    public async Task<IReadOnlyList<InviteDto>> ListAsync(CancellationToken ct = default) =>
        (await db.Invites.AsNoTracking().OrderByDescending(i => i.CreatedAtUtc).Take(200).ToListAsync(ct))
        .Select(ToDto).ToList();

    public async Task<CreatedInviteDto> CreateAsync(string address, Guid createdByUserId, CancellationToken ct = default)
    {
        address = Normalize(address);
        if (await users.FindByEmailAsync(address) is not null)
            throw new InvalidOperationException("That person already has an account.");

        // one live link per address: inviting again makes the earlier link useless
        db.Invites.RemoveRange(await db.Invites.Where(i => i.Email == address && i.UsedAtUtc == null).ToListAsync(ct));

        var token = tokens.CreateRefreshToken(); // same needs: random, opaque, stored only as a hash
        var invite = new Invite
        {
            Email = address,
            TokenHash = tokens.HashRefreshToken(token),
            CreatedByUserId = createdByUserId,
            ExpiresAtUtc = DateTime.UtcNow.Add(Lifetime)
        };
        db.Invites.Add(invite);
        await db.SaveChangesAsync(ct);

        var link = options.FrontendLink("register", ("email", address), ("invite", token));
        await SendAsync(address, link, ct);
        return new CreatedInviteDto(ToDto(invite), link);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        if (await db.Invites.FindAsync([id], ct) is not { } invite) return false;
        db.Invites.Remove(invite);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> IsValidAsync(string? token, string address, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        var hash = tokens.HashRefreshToken(token);
        address = Normalize(address);
        return await db.Invites.AnyAsync(i =>
            i.TokenHash == hash && i.Email == address && i.UsedAtUtc == null && i.ExpiresAtUtc > DateTime.UtcNow, ct);
    }

    // Two requests with one link can't both succeed: the invite is for one address, and
    // Identity's unique index allows one account per address.
    public async Task MarkUsedAsync(string address, CancellationToken ct = default)
    {
        address = Normalize(address);
        foreach (var invite in await db.Invites.Where(i => i.Email == address && i.UsedAtUtc == null).ToListAsync(ct))
            invite.UsedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    // the admin also gets the link on screen, so a mail outage must not fail the invite
    private async Task SendAsync(string address, string link, CancellationToken ct)
    {
        try
        {
            await email.SendAsync(address, "You're invited to StudyApp",
                "<p>You have been invited to create a StudyApp account.</p>" +
                $"<p><a href=\"{WebUtility.HtmlEncode(link)}\">Create your account</a></p>" +
                "<p>The link works once, for this email address, and expires in 7 days.</p>", ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not email an invitation");
        }
    }

    private static string Normalize(string address) => address.Trim().ToLowerInvariant();

    private static InviteDto ToDto(Invite i) => new(i.Id, i.Email, i.CreatedAtUtc, i.ExpiresAtUtc, i.UsedAtUtc);
}
