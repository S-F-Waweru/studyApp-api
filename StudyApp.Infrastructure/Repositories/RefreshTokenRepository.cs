using Microsoft.EntityFrameworkCore;
using StudyApp.Application.Repositories;
using StudyApp.Domain.Entities;
using StudyApp.Infrastructure.Persistence;

namespace StudyApp.Infrastructure.Repositories;

public class RefreshTokenRepository :IRefreshTokenRepository
{
    
    private readonly AppDbContext _context;

    public RefreshTokenRepository(AppDbContext context)
    {
        _context = context;
    }
    
    
    public Task AddAsync(RefreshToken token, CancellationToken ct = default)
    {
        _context.RefreshTokens.Add(token);
        return _context.SaveChangesAsync(ct);
    }

    // tracked on purpose: RotateAsync mutates this instance and relies on
    // change tracking instead of re-attaching it explicitly
    public Task<RefreshToken?> GetByHashAsync(string tokenHash, CancellationToken ct = default) =>
        _context.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash, ct);
    

    public async Task<bool> RotateAsync(RefreshToken current, RefreshToken replacement, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        // the revoke and the insert either both land or neither does, so a crash can never
        // consume a token without issuing its replacement
        await using var transaction = await _context.Database.BeginTransactionAsync(ct);

        // conditional UPDATE instead of mutating the tracked entity: if two refreshes race,
        // Postgres makes the second wait on the row lock, re-checks RevokedAtUtc IS NULL and
        // updates nothing — so exactly one caller gets a replacement token
        var claimed = await _context.RefreshTokens
            .Where(t => t.Id == current.Id && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAtUtc, now)
                .SetProperty(t => t.ReplacedByTokenId, replacement.Id)
                .SetProperty(t => t.RevocationReason, "rotated"), ct);

        if (claimed == 0) return false; // disposing the transaction rolls it back

        _context.RefreshTokens.Add(replacement);
        await _context.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task RevokeFamilyAsync(Guid familyId, string reason, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow; 
        
        // set-based update: a replay attempt must revoke every descendant at once,
        // and it must not be defeated by stale tracked entities in this context
        await _context.RefreshTokens.
                Where(t => t.FamilyId == familyId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAtUtc, now)
                .SetProperty(t => t.RevocationReason, reason)
                , ct
            );

    }

    public async Task RevokeAllForUserAsync(Guid userId, string reason, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        await _context.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAtUtc, now)
                .SetProperty(t => t.RevocationReason, reason)
                , ct
            );
    }

    public Task<int> PruneExpiredAsync(Guid userId, DateTime expiredBeforeUtc, CancellationToken ct = default) =>
        _context.RefreshTokens
            .Where(t => t.UserId == userId && t.ExpiresAtUtc < expiredBeforeUtc)
            .ExecuteDeleteAsync(ct);
}