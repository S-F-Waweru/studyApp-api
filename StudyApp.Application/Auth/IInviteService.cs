using System.ComponentModel.DataAnnotations;

namespace StudyApp.Application.Auth;

public record CreateInviteRequest([Required, EmailAddress, MaxLength(256)] string Email);
public record InviteDto(Guid Id, string Email, DateTime CreatedAtUtc, DateTime ExpiresAtUtc, DateTime? UsedAtUtc);
public record CreatedInviteDto(InviteDto Invite, string Link); // the only time the link is readable

public interface IInviteService
{
    Task<IReadOnlyList<InviteDto>> ListAsync(CancellationToken ct = default);

    // replaces an earlier unused invite for the same address;
    // throws InvalidOperationException when the address already has an account
    Task<CreatedInviteDto> CreateAsync(string email, Guid createdByUserId, CancellationToken ct = default);

    Task<bool> DeleteAsync(Guid id, CancellationToken ct = default);

    Task<bool> IsValidAsync(string? token, string email, CancellationToken ct = default);
    Task MarkUsedAsync(string email, CancellationToken ct = default);
}
