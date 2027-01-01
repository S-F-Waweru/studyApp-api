namespace StudyApp.Domain.Entities;

// Marks a row that belongs to one user. AppDbContext stamps OwnerUserId on insert
// and applies a global query filter, so repositories never filter by owner themselves.
public interface IOwnedEntity
{
    Guid? OwnerUserId { get; set; }
}
