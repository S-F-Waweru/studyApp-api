---
title: "Repositories, function by function"
description: "Every repository interface and its EF Core implementation — what each method does, what SQL it produces, and the details that matter (tracking, Include, FindAsync and filters)."
sidebar:
  order: 2
---

Interfaces live in `StudyApp.Application/Repositories/`, implementations in
`StudyApp.Infrastructure/Repositories/`. All are **scoped** and receive the request's
`AppDbContext`. Every query passes through the [ownership filters](../appdbcontext-and-ownership/).

## A note on `FindAsync` and filters

Most `GetByIdAsync` methods use `FindAsync(id)`. `FindAsync` first checks the change tracker
(already-loaded entity, no SQL) and otherwise runs a query, **and that query applies global
query filters**. So `FindAsync(someoneElsesId)` returns `null`, which is why "not yours" and
"doesn't exist" look identical everywhere.

## `WorkspaceRepository` (`IWorkrepository`)

| Method | Does |
|---|---|
| `GetByIdAsync(id)` | `FindAsync` |
| `GetAllAsync()` | All (of the user's) workspaces, newest first |
| `CreateAsync(w)` | `Add` + `SaveChanges` (owner stamped) |
| `UpdateAsync(w)` | `Update` + `SaveChanges` |
| `DeleteAsync(id)` | `Find`, then `Remove` + `SaveChanges` |

:::caution[Deleting a workspace leaves orphans]
Only the `Workspaces` row is removed. Its folders, notes, scribbles, documents (and files),
chat sessions and **vector chunks** remain, and no `*Deleted` events are published. Folders
become invisible (their filter requires the workspace), chats can no longer resolve the
workspace target (409), and the orphaned chunks are unreachable through any filter. So nothing
leaks, but data and disk space accumulate. A proper delete would cascade through the services
so each item publishes its delete event.
:::

## `FolderRepository` (`IFolderRepository`)

| Method | Does |
|---|---|
| `GetByIdAsync(id)` | `FindAsync` (filter = workspace owned by the user) |
| `GetChildrenAsync(parentId, workspaceId)` | Direct children (`ParentFolderId == parentId`; `null` = root level), by name |
| `AddAsync`, `UpdateAsync`, `DeleteAsync` | Standard |
| `GetDescendantIdsAsync(folderId)` | Recursive CTE, folder + all descendants. **Raw SQL** |
| `GetAllFolderIdsInWorkspaceAsync(workspaceId)` | Recursive CTE from root folders. **Raw SQL** |
| `GetAncestorIdsAsync(folderId)` | Recursive CTE up the parent chain. **Raw SQL** |

The CTEs are explained in [Folder CTEs](../folder-ctes/).

:::caution[Deleting a folder with children]
The self-FK is `Restrict`, so deleting a folder that has sub-folders throws a `DbUpdateException`
(HTTP 500). Items filed in a deleted folder are orphaned like the workspace case above.
:::

## `NoteRepository` (`INoteRepository`)

| Method | Does |
|---|---|
| `GetByIdAsync`, `AddAsync`, `UpdateAsync`, `DeleteAsync` | Standard |
| `GetByScopeAsync(scopeId, scopeType)` | Notes filed in one workspace or folder, newest first. Uses the `(OwnerUserId, ScopeId, ScopeType)` index |
| `GetByScopesAsync(scopeIds)` | Notes in any of several scopes. Unused ("for parent-level aggregation later") |

`ScribbleRepository` and `DocumentRepository` have the same shape.

## `NoteScribbleLinkRepository`

```csharp
public async Task LinkAsync(Guid noteId, Guid scribbleId)
{
    var exists = await _context.NoteScribbleLinks.AnyAsync(l => l.NoteId == noteId && l.ScribbleId == scribbleId);
    if (exists) return;                 // idempotent
    _context.NoteScribbleLinks.Add(new NoteScribbleLink { NoteId = noteId, ScribbleId = scribbleId });
    await _context.SaveChangesAsync();
}
```

| Method | Does |
|---|---|
| `LinkAsync` / `UnlinkAsync` | Idempotent add/remove of the pair |
| `GetLinkedScribbleIdsAsync(noteId)` / `GetLinkedNoteIdsAsync(scribbleId)` | Used by `ScopeResolver` for `IncludeLinked` |

Links are filtered by **note ownership**. `ScribbleService.LinkToNoteAsync` additionally checks
that both ends are visible before linking.

## `ChatSessionRepository`, `ChatMessageRepository`

```csharp
// Targets MUST be loaded: scope resolution runs off this collection on every message.
public async Task<ChatSession?> GetByIdAsync(Guid id) =>
    await _context.ChatSessions.Include(s => s.Targets).FirstOrDefaultAsync(s => s.Id == id);
```

`Include(s => s.Targets)` eagerly loads the child rows in the same query (a `LEFT JOIN`).
Without it, `session.Targets` would be an empty list, since lazy loading isn't enabled.

```csharp
public async Task<List<ChatMessage>> GetRecentAsync(Guid chatSessionId, int count)
{
    var messages = await _context.ChatMessages
        .Where(m => m.ChatSessionId == chatSessionId)
        .OrderByDescending(m => m.CreatedAt)
        .Take(count)
        .ToListAsync();

    messages.Reverse(); // chronological order for prompt assembly
    return messages;
}
```

"Last N in chronological order" = take the newest N descending, then reverse in memory.

## `AiSettingsRepository`

Per-request cached single row with an upsert. See
[AI settings](../../ai-providers/settings-and-configured-services/#aisettingsrepository-get-with-a-per-request-cache).

## `VectorChunkRepository`

Search and replace. See [Search queries](../../retrieval/search-queries/) and
[Vector storage](../../indexing/vector-storage-and-reindex/).

## `SourceIndexStatusRepository`

Status writes and fingerprint reads for the worker. See
[Vector storage](../../indexing/vector-storage-and-reindex/#status-writes-sourceindexstatusrepository).

## `RefreshTokenRepository`

Rotation with a conditional `UPDATE` inside a transaction. See
[Refresh-token rotation](../../auth/refresh-token-rotation/).

## Pattern notes

- **Each method saves immediately** (`SaveChangesAsync` inside the repository). Simple, but a
  service can't group two repository calls into one transaction. `ReplaceForSourceAsync` and
  `RotateAsync` open explicit transactions where atomicity matters.
- **Updates use `_context.X.Update(entity)`** on an entity that's already tracked (it was
  loaded in the same request). `Update` marks *all* columns modified. Since it's tracked,
  calling just `SaveChangesAsync()` would update only the changed columns.
- **No pagination** anywhere: list endpoints return everything in a scope.
