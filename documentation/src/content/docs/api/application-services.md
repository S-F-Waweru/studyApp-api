---
title: "CRUD services, function by function"
description: "WorkspaceService, FolderService, NoteService, ScribbleService and DocumentService — what each method validates, writes and publishes, and the DTOs they return."
sidebar:
  order: 4
---

These services in `StudyApp.Application/` sit between controllers and repositories. Every
content write follows one recipe:

```text
1. check the target scope belongs to the caller      (IScopeResolver.EnsureScopeAccessibleAsync)
2. build the entity                                   (OwnerUserId is stamped later by AppDbContext)
3. save through the repository
4. publish a DomainEvent                              (indexing happens in the background)
5. map to a DTO record
```

## `WorkspaceService`

| Method | Behaviour |
|---|---|
| `CreateAsync(request)` | `Description`/`CustomInstructions` trimmed and blank → `null` (`NullIfBlank`) |
| `GetByIsAsync(id)` | Typo kept in the interface name. Returns `null` if not visible |
| `GetAllAsync()` | Mapped with `workspaces.Select(ToDto)` (a **method group** as the lambda) |
| `UpdateAsync(id, request)` | `Name` always replaced. `Description`/`CustomInstructions`: `null` keeps, blank clears, otherwise replaces |
| `DeleteAsync(id)` | Looks up first (ownership), then deletes. No cascade, no events |

```csharp
private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
```

`CustomInstructions` feeds every chat prompt in the workspace
([System prompt](../../chat/system-prompt/#workspace-context)).

## `FolderService`

| Method | Behaviour |
|---|---|
| `CreateAsync(request)` | Workspace must be visible, **and** the parent (if any) must be visible **and in the same workspace**, else `ResourceNotFoundException` → 404. This keeps folder trees within one owner, which the raw-SQL CTEs rely on |
| `GetByIdAsync`, `GetChildrenAsync` | Reads |
| `GetDescendantScopeIdsAsync(id)` | Direct CTE call (see the [caution](../../data/folder-ctes/)) |
| `UpdateAsync(id, { name })` | Rename only. Folders can't be moved |
| `DeleteAsync(id)` | No cascade |

## `NoteService`

| Method | Publishes |
|---|---|
| `CreateAsync` | scope check → add → `NoteCreated` |
| `UpdateAsync` | sets `UpdatedAt` → update → `NoteUpdated` |
| `DeleteAsync` | delete → `NoteDeleted` |
| `GetByIdAsync`, `GetByScopeAsync` | — |

```csharp
public async Task<NoteDto> CreateAsync(CreateNoteRequest request)
{
    // filing into another user's folder would inject this note into their chats
    await _scopes.EnsureScopeAccessibleAsync(request.ScopeId, request.ScopeType);
    ...
}
```

The comment names the actual threat: without the check, a user could create a note inside
*your* folder (by guessing its id), and *your* chats would retrieve and cite it. That's
**cross-tenant prompt injection**.

## `ScribbleService`

Same as notes, plus:

```csharp
public async Task<bool> UpdateAsync(Guid id, UpdateScribbleRequest request)
{
    var scribble = await _repository.GetByIdAsync(id);
    if (scribble is null) return false;

    scribble.Title = request.Title;
    scribble.CanvasData = request.CanvasData;
    scribble.ExtractedText = null; // canvas changed — stale extraction, re-run pipeline
    scribble.UpdatedAt = DateTime.UtcNow;
    await _repository.UpdateAsync(scribble);
    await PublishAsync(scribble, DomainEventType.ScribbleUpdated);
    return true;
}

// both ends must belong to the caller: a link is how IncludeLinked pulls content into a chat
public async Task<bool> LinkToNoteAsync(Guid scribbleId, Guid noteId)
{
    if (await _repository.GetByIdAsync(scribbleId) is null || await _notes.GetByIdAsync(noteId) is null)
        return false;

    await _links.LinkAsync(noteId, scribbleId);
    return true;
}
```

Every autosave publishes `ScribbleUpdated`. The worker's fingerprint check makes the
common case (moving shapes) free.

## `DocumentService`

```csharp
public async Task<DocumentDto> UploadAsync(Guid scopeId, ScopeType scopeType, string filename, Stream content,
                                           string contentType, long sizeBytes)
{
    // checked before the bytes hit the disk, so a rejected upload leaves nothing behind
    await _scopes.EnsureScopeAccessibleAsync(scopeId, scopeType);

    var id = Guid.NewGuid();
    var storagePath = await _storage.SaveAsync("documents", $"{id}_{filename}", content);

    var document = new Document
    {
        Id = id, ScopeId = scopeId, ScopeType = scopeType, Filename = filename, StoragePath = storagePath,
        ContentType = contentType, SizeBytes = sizeBytes, IndexStatus = IndexStatus.Pending
    };
    await _repository.AddAsync(document);

    await _events.PublishAsync(new DomainEvent(DomainEventType.DocumentCreated, document.Id, SourceType.Document,
        document.ScopeId, document.ScopeType.ToString().ToLowerInvariant(), document.StoragePath, DateTime.UtcNow));

    return ToDto(document);
}
```

1. **Authorise first**, before writing any bytes.
2. Generate the id **in C#**, so it can prefix the file name before the row exists (unique names
   even for identical uploads).
3. Save bytes → insert row → publish. If the insert fails, the file is orphaned (no
   compensation).

| Method | Behaviour |
|---|---|
| `GetByScopeAsync` | The list the client polls for `indexStatus` |
| `DeleteAsync` | File → row → `DocumentDeleted` (chunks removed by the worker) |
| `GetContentAsync` | Opens the stream. MIME type from the **extension** (pdf, png, jpg, txt/md → `text/plain`, docx, xlsx, else octet-stream). `.pptx` and `.webp` fall back to octet-stream |
| `ReplaceAsync` | Swap the bytes, clear `ContentHash` (forces re-extraction), `Pending`, `DocumentUpdated`. **Not exposed** by any endpoint yet |

See [File storage](../../data/file-storage/) for the file-name sanitisation caution.

## DTO catalogue

| DTO | Fields |
|---|---|
| `WorkSpaceDto` | `Id, Name, Description?, CustomInstructions?, CreatedAt` |
| `FolderDto` | `Id, WorkspaceId, ParentFolderId?, Name, CreatedAt` |
| `NoteDto` | `Id, ScopeId, ScopeType, Title, Content, CreatedAt, UpdatedAt?` |
| `ScribbleDto` | `Id, ScopeId, ScopeType, Title, CanvasData, ExtractedText?, CreatedAt, UpdatedAt?` |
| `DocumentDto` | `Id, ScopeId, ScopeType, Filename, CreatedAt, ContentType?, IndexStatus, ChunkCount, PageCount?, ExtractionError?, IndexedAt?` |
| `ChatSessionDto` | `Id, ScopeId, ScopeType, Title, CreatedAt, Targets?` |
| `ChatMessageDto` | `Id, Role ("user"/"assistant"), Content, RetrievedChunkIds, CreatedAt, Sources?` |
| `ChatScopeSummaryDto` | `SessionId, DeclaredTargets, ResolvedChunks, Targets` |
| `UserDto` | `Id, Email, DisplayName?, EmailConfirmed, Roles` |
| `AuthTokenDto` | `AccessToken, ExpiresAtUtc, RefreshToken, RefreshTokenExpiresAtUtc, User` |
| `AiSettingsDto` | providers, URLs, models, `*ApiKeySet`, `*ApiKeyPreview`, `Guardrails`, `SystemPromptTemplate`, `EmbeddingDimensions`, `UpdatedAt` |

Request records carry **no explicit validation attributes**. Because nullable reference types are
enabled, MVC treats non-nullable `string` parameters as **implicitly required**, so a missing
`title` already returns a 400 envelope with field errors. Lengths aren't checked, though: a
title longer than the `varchar(300)` column passes validation and fails at `SaveChanges` (500).
An empty string also passes. Adding `[StringLength(300, MinimumLength = 1)]` on the record
parameters (with `[property: …]`) turns these into 400s through the existing
`InvalidModelStateResponseFactory`.
