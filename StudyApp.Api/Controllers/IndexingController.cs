using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StudyApp.Application.Auth;
using StudyApp.Application.Common;
using StudyApp.Application.Indexing;

namespace StudyApp.Api.Controllers;

[ApiController]
[Route("api/indexing")]
public class IndexingController : ApiControllerBase
{
    private readonly IIndexReindexService _reindex;
    private readonly IOwnershipFilterBypass _ownership;

    public IndexingController(IIndexReindexService reindex, IOwnershipFilterBypass ownership)
    {
        _reindex = reindex;
        _ownership = ownership;
    }

    // any user, for their own sources: the lookups go through the ownership filter
    [HttpPost("reindex/{sourceType}/{sourceId:guid}")]
    public async Task<IActionResult> ReindexSource(string sourceType, Guid sourceId, CancellationToken ct) =>
        Success(new { queued = await _reindex.ReindexSourceAsync(sourceType, sourceId, ct) });

    // every user's stale sources, so it needs the filter suspended — and therefore admin
    [Authorize(Roles = Roles.Admin)]
    [HttpPost("reindex")]
    public async Task<IActionResult> ReindexAll(CancellationToken ct)
    {
        using var _ = _ownership.Suspend();
        return Success(new { queued = await _reindex.ReindexStaleAsync(500, ct) });
    }
}