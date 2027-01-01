using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using StudyApp.Application.Auth;
using StudyApp.Application.Common;
using StudyApp.Application.Events;
using StudyApp.Application.Repositories;
using StudyApp.Domain.Entities;
using StudyApp.Infrastructure.Persistence;

namespace StudyApp.Tests;

public sealed class TestCurrentUser : ICurrentUser
{
    public Guid? UserId { get; init; }
    public bool IsAuthenticated => UserId is not null;
    public bool IsSystemContext { get; init; }

    public static TestCurrentUser For(Guid userId) => new() { UserId = userId };
    public static TestCurrentUser System() => new() { IsSystemContext = true };
    public static TestCurrentUser Anonymous() => new();
}

// One named InMemory database shared by several contexts, each acting as a different caller.
public sealed class TestDatabase
{
    private readonly string _name = Guid.NewGuid().ToString();

    public AppDbContext As(ICurrentUser user) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(_name).Options, user);

    public AppDbContext As(Guid userId) => As(TestCurrentUser.For(userId));
    public AppDbContext AsSystem() => As(TestCurrentUser.System());
}

public sealed class NullEventPublisher : IEventPublisher
{
    public List<DomainEvent> Published { get; } = new();

    public Task PublishAsync(DomainEvent domainEvent)
    {
        Published.Add(domainEvent);
        return Task.CompletedTask;
    }
}

public sealed record SentEmail(string To, string Subject, string HtmlBody)
{
    // the first link in the body, with its query string parsed
    public (string Path, Dictionary<string, string> Query) Link()
    {
        var href = Regex.Match(HtmlBody, "href=\"([^\"]+)\"").Groups[1].Value;
        var uri = new Uri(WebUtility.HtmlDecode(href));
        var query = QueryHelpers.ParseQuery(uri.Query).ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
        return (uri.AbsolutePath, query);
    }
}

public sealed class CapturingEmailSender : IEmailSender
{
    public List<SentEmail> Sent { get; } = new();
    public bool Fails { get; set; }

    public Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct = default)
    {
        if (Fails) throw new InvalidOperationException("SMTP is down");
        Sent.Add(new SentEmail(to, subject, htmlBody));
        return Task.CompletedTask;
    }
}

// Mirrors RefreshTokenRepository's contract in memory. The real one uses ExecuteUpdate and a
// transaction, which the InMemory provider cannot run; RefreshTokenRotationPostgresTests covers it.
public sealed class FakeRefreshTokenRepository : IRefreshTokenRepository
{
    public List<RefreshToken> Tokens { get; } = new();

    // simulates losing the race to a concurrent refresh of the same token
    public bool LoseNextRotation { get; set; }

    public Task AddAsync(RefreshToken token, CancellationToken ct = default)
    {
        Tokens.Add(token);
        return Task.CompletedTask;
    }

    public Task<RefreshToken?> GetByHashAsync(string tokenHash, CancellationToken ct = default) =>
        Task.FromResult(Tokens.FirstOrDefault(t => t.TokenHash == tokenHash));

    public Task<bool> RotateAsync(RefreshToken current, RefreshToken replacement, CancellationToken ct = default)
    {
        if (LoseNextRotation || current.RevokedAtUtc is not null)
        {
            LoseNextRotation = false;
            return Task.FromResult(false);
        }

        current.RevokedAtUtc = DateTime.UtcNow;
        current.ReplacedByTokenId = replacement.Id;
        current.RevocationReason = "rotated";
        Tokens.Add(replacement);
        return Task.FromResult(true);
    }

    public Task RevokeFamilyAsync(Guid familyId, string reason, CancellationToken ct = default)
    {
        Revoke(t => t.FamilyId == familyId, reason);
        return Task.CompletedTask;
    }

    public Task RevokeAllForUserAsync(Guid userId, string reason, CancellationToken ct = default)
    {
        Revoke(t => t.UserId == userId, reason);
        return Task.CompletedTask;
    }

    public Task<int> PruneExpiredAsync(Guid userId, DateTime expiredBeforeUtc, CancellationToken ct = default) =>
        Task.FromResult(Tokens.RemoveAll(t => t.UserId == userId && t.ExpiresAtUtc < expiredBeforeUtc));

    private void Revoke(Func<RefreshToken, bool> match, string reason)
    {
        foreach (var token in Tokens.Where(t => t.RevokedAtUtc is null && match(t)))
        {
            token.RevokedAtUtc = DateTime.UtcNow;
            token.RevocationReason = reason;
        }
    }
}
