namespace StudyApp.Application.Common;

// Lets an admin-only operation see every user's rows for the rest of the current request scope.
// Use with `using var _ = bypass.Suspend();` and only behind [Authorize(Roles = Roles.Admin)].
public interface IOwnershipFilterBypass
{
    IDisposable Suspend();
}
