namespace StudyApp.Application.Auth;

// Who is making this request. Null outside an authenticated HTTP call —
// the background worker and design-time tooling have no user.
public interface ICurrentUser
{
    Guid? UserId { get; }
    bool IsAuthenticated { get; }

    // true when there is no HTTP request at all (background worker, startup migration).
    // Only then may data access skip the per-user ownership filter; an HTTP request
    // without a valid user sees nothing rather than everything.
    bool IsSystemContext { get; }
}
