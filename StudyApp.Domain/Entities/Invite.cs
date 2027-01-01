namespace StudyApp.Domain.Entities;

// Lets one email address create an account, once.
public class Invite
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Email { get; set; } = default!; // lower case
    public string TokenHash { get; set; } = default!; // the link itself is shown once and never stored
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? UsedAtUtc { get; set; }
}
