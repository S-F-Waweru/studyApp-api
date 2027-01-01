using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StudyApp.Application.Auth;

namespace StudyApp.Api.Controllers;

[ApiController]
[Route("api/invites")]
[Authorize(Roles = Roles.Admin)]
public class InvitesController(IInviteService invites, ICurrentUser currentUser) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) => Success(await invites.ListAsync(ct));

    [HttpPost]
    public async Task<IActionResult> Create(CreateInviteRequest request, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId) return Fail(401, "Invalid token subject.");
        try
        {
            return Success(await invites.CreateAsync(request.Email, userId, ct), 201);
        }
        catch (InvalidOperationException ex)
        {
            return Fail(400, ex.Message);
        }
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        await invites.DeleteAsync(id, ct) ? Success<object?>(null, 204) : Fail(404, "Invitation not found.");
}
