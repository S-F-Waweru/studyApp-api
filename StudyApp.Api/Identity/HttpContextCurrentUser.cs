using System.Security.Claims;
using StudyApp.Application.Auth;

namespace StudyApp.Api.Identity;

public sealed class HttpContextCurrentUser : ICurrentUser
{
    // MapInboundClaims is false in Program.cs, so the JWT claim is the raw "sub",
    // not the long ClaimTypes.NameIdentifier URI it would otherwise become
    private const string SubjectClaim = "sub";

    private readonly IHttpContextAccessor _accessor;
    public HttpContextCurrentUser(IHttpContextAccessor accessor) => _accessor = accessor;

    public Guid? UserId
    {
        get
        {
            var raw = _accessor.HttpContext?.User.FindFirstValue(SubjectClaim);
            return Guid.TryParse(raw, out var id) ? id : null;
        }
    }

    public bool IsAuthenticated => UserId is not null;

    public bool IsSystemContext => _accessor.HttpContext is null;
}
