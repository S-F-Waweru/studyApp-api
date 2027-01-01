---
title: "Controllers, function by function"
description: "Each of the ten controllers explained action by action — attributes, model binding, status mapping — plus the ASP.NET Core concepts they rely on."
sidebar:
  order: 3
---

## ASP.NET Core concepts used here

| Concept | Example | Meaning |
|---|---|---|
| `[ApiController]` | every controller | Automatic 400 on invalid model state, `[FromBody]` inferred for complex types, binding-source inference |
| `[Route("api/notes")]` | class | Route prefix |
| `[HttpGet("{id:guid}", Name = "GetNoteById")]` | action | Route template with a **constraint** (`:guid`: a non-GUID gets 404, not a binding error) and a **name** for `Url.RouteUrl` |
| `[FromQuery]` | `GetByScope([FromQuery] Guid scopeId, [FromQuery] ScopeType scopeType)` | Bind from the query string. Enums bind from their names |
| `[FromForm]` + `IFormFile` | document upload | Multipart form fields and file |
| `CancellationToken ct` | `IndexingController` | Bound automatically to `HttpContext.RequestAborted` |
| `[AllowAnonymous]`, `[Authorize(Roles = …)]` | auth/admin | Override the fallback policy |
| `[EnableRateLimiting("login")]` | auth | Attach a limiter policy |

Controllers are **thin**: bind → call one service method → map the result to `Success`/`Fail`.

## `WorkspacesController`

| Action | Notes |
|---|---|
| `Create(CreateWorspaceRequest)` | 201 with `Location: /api/workspaces/{id}` via `Url.RouteUrl("GetWorkspaceById", …)` |
| `GetById(Guid id)` | `_service.GetByIsAsync` (sic) → 404 says "Note not found" (copy-paste message) |
| `GetAll()` | The user's workspaces |
| `Update(id, request)` | 204 / 404 |
| `Delete(id)` | 204 / 404. Doesn't cascade (see [Repositories](../../data/repositories/#workspacerepository-iworkrepository)) |

## `FoldersController`

| Action | Notes |
|---|---|
| `Create` | `FolderService` throws `ResourceNotFoundException` for a foreign workspace or parent → filter → 404 |
| `GetById` | 404 message says "Note not found" (copy-paste) |
| `GetChildren(workspaceId, parentFolderId?)` | `null` parent = root folders |
| `GetDescendants(id)` | CTE without an ownership pre-check (see [Folder CTEs](../../data/folder-ctes/)) |
| `Update` / `Delete` | 404 message says "Scribble not found" (copy-paste) |

## `NotesController`

| Action | Notes |
|---|---|
| `Create` | 201. The service checks scope ownership, saves and publishes `NoteCreated`. Leftover `Console.WriteLine` debugging prints the DTO to stdout |
| `GetById` | Also has debug `Console.WriteLine`s |
| `GetByScope`, `Update`, `Delete` | Standard |

:::tip[Replace `Console.WriteLine` with `ILogger`]
`Console.WriteLine` bypasses log levels, structured fields and the OpenTelemetry exporter, and
it prints note contents to the container log. Inject `ILogger<NotesController>` and use
`_logger.LogDebug("Created note {NoteId}", result.Id)`, or just remove them.
:::

## `ScribblesController`

| Action | Notes |
|---|---|
| `Create`, `GetById`, `GetByScope`, `Update`, `Delete` | Like notes. `Update` is called on every Excalidraw autosave (debounced 800 ms client-side) |
| `Link(id, noteId)` | `POST /{id}/link/{noteId}`. Both ends must be visible, else 404 |
| `Unlink(id, noteId)` | Always 204 (idempotent) |

## `DocumentsController`

```csharp
[HttpPost("upload")]
public async Task<IActionResult> Upload([FromForm] Guid scopeId, [FromForm] ScopeType scopeType, IFormFile file)
{
    await using var stream = file.OpenReadStream();
    var contentType = string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType;

    var result = await _service.UploadAsync(scopeId, scopeType, file.FileName, stream, contentType, file.Length);
    return Success(result);
}

[HttpGet("{id:guid}/content")]
public async Task<IActionResult> GetContent(Guid id)
{
    var result = await _service.GetContentAsync(id);
    if (result is null) return Fail(404, "Document not found");

    var (stream, contentType, filename) = result.Value;
    return File(stream, contentType, filename); // bypasses the ApiResponse envelope on purpose
}
```

- `IFormFile` gives a stream over the uploaded part. ASP.NET buffers large uploads to a temp file.
  The default request size limit is ~28.6 MB (Kestrel `MaxRequestBodySize`), and multipart's
  default limit is 128 MB.
- Upload returns **200**, not 201.
- `File(stream, contentType, filename)` streams the bytes and sets
  `Content-Disposition: attachment; filename=…`. Because it's `attachment`, browsers download
  rather than display. For inline PDF previews, omit the file name or set `inline`.
- `result.Value` unwraps a nullable **tuple**, and `var (a, b, c) = …` deconstructs it.

## `ChatController`

| Action | Status mapping |
|---|---|
| `CreateSession` | `InvalidOperationException` → 400 (no targets, invalid target) |
| `SendMessage` | `ScopeUnavailableException` → **409**, `InvalidOperationException` → 404 |
| `GetScope` | No try/catch: unknown session → 500 |
| `GetHistory` | Unknown session → 200 `[]` (the filtered query returns nothing) |
| `GetSessions(scopeId, scopeType)` | Sessions listed under a location |

## `IndexingController`

```csharp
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
```

`new { queued = … }` is an anonymous object returned as `data`.

## `AiSettingsController`

```csharp
// instance-wide provider settings, including API keys: admin only
[Authorize(Roles = Roles.Admin)]
[Route("api/ai")]
public class AiSettingsController : ApiControllerBase
```

`[Authorize(Roles = …)]` at **class** level protects every action. `Update` maps the service's
`InvalidOperationException` (validation) to 400.

## `InvitesController`

Admin only. `List`, `Create` and `Delete` call `IInviteService`; see
[Invitations](../../auth/roles-and-email/#invitations). `Create` answers 201 with the link, which can't be read again later.

## `AuthController`

Covered in [AuthService](../../auth/auth-service/). The controller's own logic:

```csharp
// answers that must look identical whether or not the email exists
private const string CheckYourEmail = "If that email can receive messages, instructions are on their way.";

[HttpPost("login")]
public async Task<IActionResult> Login(LoginRequest request)
{
    var result = await _auth.LoginAsync(request);
    return result switch
    {
        { Tokens: { } tokens } => Success(tokens),
        { Failure: LoginFailure.EmailNotConfirmed } => Fail(403, "Confirm your email address before signing in."),
        _ => Fail(401, "Invalid email or password.")
    };
}

[Authorize]
[HttpGet("me")]
public async Task<IActionResult> Me()
{
    if (_currentUser.UserId is not { } userId)
        return Fail(401, "Invalid token subject.");
    var user = await _auth.GetUserAsync(userId);
    return user is null ? Fail(404, "User not found.") : Success(user);
}
```

- `[Authorize]` on `me`, `change-password` and `logout-all` is redundant with the fallback
  policy, but it documents intent.
- The `switch` on a **result object** (instead of exceptions) keeps "failed login" an expected
  outcome, not an error.
