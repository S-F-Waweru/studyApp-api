---
title: "Scope resolver: retrieval as a security boundary"
description: "How chat targets (workspace, folder, note, scribble, document + linked + ancestors) are resolved into an explicit RetrievalFilter, why every expansion starts from a visible id, and why an empty filter fails loudly."
sidebar:
  order: 1
---

## Why this class matters most

`VectorChunk` has **no owner column**, and the ownership query filters don't apply to it. So
the only thing standing between a chat and **another user's chunks** is the
`RetrievalFilter` this class builds. Read it as **authorization code** first and relevance
code second.

`StudyApp.Application/Scoping/ScopeResolver.cs`

## Inputs and outputs

```csharp
// what a chat is pointed at (from ChatSessionScope rows)
public record ScopeTarget(
    ChatScopeType TargetType,     // Workspace | Folder | Document | Note | Scribble
    Guid TargetId,
    bool IncludeLinked = true,    // note <-> its linked scribbles
    bool IncludeAncestors = false // also the surrounding folder/workspace
);

// what retrieval may read: explicit id lists
public sealed record RetrievalFilter
{
    public required IReadOnlyList<Guid> WorkspaceIds { get; init; }   // chunks filed directly in these workspaces
    public required IReadOnlyList<Guid> FolderIds { get; init; }      // chunks filed in these folders
    public required IReadOnlyList<Guid> DocumentIds { get; init; }    // these specific documents
    public required IReadOnlyList<Guid> NoteIds { get; init; }
    public required IReadOnlyList<Guid> ScribbleIds { get; init; }

    public bool IsEmpty => WorkspaceIds.Count == 0 && FolderIds.Count == 0 && DocumentIds.Count == 0
                           && NoteIds.Count == 0 && ScribbleIds.Count == 0;

    public int DeclaredTargetCount => WorkspaceIds.Count + FolderIds.Count + DocumentIds.Count + NoteIds.Count + ScribbleIds.Count;
}
```

The search queries then allow a chunk if **any** list matches it
([Search queries](../search-queries/)):

```text
(ScopeType = 'workspace' AND ScopeId ∈ WorkspaceIds) OR
(ScopeType = 'folder'    AND ScopeId ∈ FolderIds)    OR
(SourceType = 'document' AND SourceId ∈ DocumentIds) OR
(SourceType = 'note'     AND SourceId ∈ NoteIds)     OR
(SourceType = 'scribble' AND SourceId ∈ ScribbleIds)
```

## `ResolveAsync`, line by line

```csharp
public async Task<RetrievalFilter> ResolveAsync(IReadOnlyList<ScopeTarget> targets, CancellationToken ct = default)
{
    var workspaceIds = new HashSet<Guid>();
    var folderIds = new HashSet<Guid>();
    var documentIds = new HashSet<Guid>();
    var noteIds = new HashSet<Guid>();
    var scribbleIds = new HashSet<Guid>();
```

`HashSet`s de-duplicate automatically: a folder reached from two targets counts once.

```csharp
    foreach (var target in targets)
    {
        // the folder CTEs below are raw SQL and ignore the ownership query filter, so every
        // expansion must start from a target the caller can actually see. A target that has
        // since disappeared (or was never theirs) contributes nothing.
        if (!await IsVisibleAsync(target.TargetType, target.TargetId)) continue;
```

**The gate.** `IsVisibleAsync` looks the target up through the normal repository, and that
lookup **goes through the ownership filter**:

```csharp
private async Task<bool> IsVisibleAsync(ChatScopeType targetType, Guid targetId) => targetType switch
{
    ChatScopeType.Workspace => await _workspaces.GetByIdAsync(targetId) is not null,
    ChatScopeType.Folder => await _folders.GetByIdAsync(targetId) is not null,
    ChatScopeType.Document => await _documents.GetByIdAsync(targetId) is not null,
    ChatScopeType.Note => await _notes.GetByIdAsync(targetId) is not null,
    ChatScopeType.Scribble => await _scribbles.GetByIdAsync(targetId) is not null,
    _ => false
};
```

"Visible" means "exists **and** belongs to the current user". A forged or stale id is skipped
silently. It isn't an error here, because a chat whose targets all vanish produces an
**empty** filter, and that's handled loudly by the caller.

### Workspace targets

```csharp
        switch (target.TargetType)
        {
            case ChatScopeType.Workspace:
                workspaceIds.Add(target.TargetId);
                foreach (var id in await _folders.GetAllFolderIdsInWorkspaceAsync(target.TargetId))
                    folderIds.Add(id);
                break;
```

A workspace chat sees items filed **directly** in the workspace (`WorkspaceIds`) **and** in every
folder of the workspace, at any depth (`GetAllFolderIdsInWorkspaceAsync` is a recursive CTE
from the root folders down, see [Folder CTEs](../../data/folder-ctes/)).

### Folder targets

```csharp
            case ChatScopeType.Folder:
                foreach (var id in await _folders.GetDescendantIdsAsync(target.TargetId)) // includes self
                    folderIds.Add(id);
                if (target.IncludeAncestors)
                    await AddFolderAncestorsAsync(target.TargetId, workspaceIds, folderIds);
                break;
```

A folder chat sees the folder and all its sub-folders. With `IncludeAncestors`, it also sees
the parent chain and the workspace root:

```csharp
private async Task AddFolderAncestorsAsync(Guid folderId, HashSet<Guid> workspaceIds, HashSet<Guid> folderIds)
{
    foreach (var id in await _folders.GetAncestorIdsAsync(folderId)) folderIds.Add(id);
    var workspaceId = await ResolveOwningWorkspaceAsync(folderId, ScopeType.Folder);
    if (workspaceId is not null) workspaceIds.Add(workspaceId.Value);
}
```

Note that ancestors add only the ancestor folders **themselves**, not their other sub-trees.
For `/A/B/C` with `IncludeAncestors`, chat sees `C` (+ descendants), `B`, `A` and the
workspace-level items, but not sibling `/A/X`.

### Item targets: document, note, scribble

```csharp
            case ChatScopeType.Document:
                documentIds.Add(target.TargetId);
                if (target.IncludeAncestors)
                    await AddOwningScopeAsync(await OwningScopeOfDocumentAsync(target.TargetId), workspaceIds, folderIds);
                break;

            case ChatScopeType.Note:
                noteIds.Add(target.TargetId);
                if (target.IncludeLinked)
                    foreach (var id in await _links.GetLinkedScribbleIdsAsync(target.TargetId))
                        scribbleIds.Add(id);
                if (target.IncludeAncestors)
                    await AddOwningScopeAsync(await OwningScopeOfNoteAsync(target.TargetId), workspaceIds, folderIds);
                break;

            case ChatScopeType.Scribble:
                scribbleIds.Add(target.TargetId);
                if (target.IncludeLinked)
                    foreach (var id in await _links.GetLinkedNoteIdsAsync(target.TargetId))
                        noteIds.Add(id);
                if (target.IncludeAncestors)
                    await AddOwningScopeAsync(await OwningScopeOfScribbleAsync(target.TargetId), workspaceIds, folderIds);
                break;
        }
    }
```

- **`IncludeLinked`** follows `NoteScribbleLink` in both directions: a note chat also reads the
  drawings linked to it, and the reverse. The link repository goes through the ownership filter
  (links inherit the note's owner), and linking itself requires owning both ends.
- **`IncludeAncestors`** on an item widens to the folder or workspace it's filed in:

```csharp
private async Task AddOwningScopeAsync((Guid ScopeId, ScopeType ScopeType)? owning,
    HashSet<Guid> workspaceIds, HashSet<Guid> folderIds)
{
    if (owning is null) return;
    var (scopeId, scopeType) = owning.Value;

    if (scopeType == ScopeType.Workspace) { workspaceIds.Add(scopeId); return; }
    foreach (var id in await _folders.GetDescendantIdsAsync(scopeId)) folderIds.Add(id);
}
```

### Result

```csharp
    return new RetrievalFilter
    {
        WorkspaceIds = workspaceIds.ToList(),
        FolderIds = folderIds.ToList(),
        DocumentIds = documentIds.ToList(),
        NoteIds = noteIds.ToList(),
        ScribbleIds = scribbleIds.ToList()
    };
}
```

## The invariant, stated plainly

> **Every id that enters the filter was either checked through an ownership-filtered lookup, or
> derived by raw SQL from an id that was.**

The raw-SQL CTEs (`GetDescendantIdsAsync`, `GetAllFolderIdsInWorkspaceAsync`,
`GetAncestorIdsAsync`) **ignore** query filters. They're safe only because they start from
a visible folder or workspace, and because `FolderService.CreateAsync` guarantees a parent is in
the same workspace, so a walk can never cross into another user's tree. Break either rule
and data leaks.

## Empty means failure, not "search everything"

```csharp
// ChatService.SendMessageAsync
var filter = await _scopeResolver.ResolveAsync(targets);

// 2. NEVER widen silently — a dead scope must fail loudly
if (filter.IsEmpty)
    throw new ScopeUnavailableException("The selected chat scope no longer contains any material.");
```

`ScopeUnavailableException` → **HTTP 409** in `ChatController`. The Angular client shows "Everything
in this chat's scope was deleted…". A naive implementation might fall back to "no filter = all
chunks", which in a multi-user system is a data breach.

:::note[Empty filter vs. no chunks]
`IsEmpty` is about **ids**, not chunks. A workspace with no indexed content still yields
`WorkspaceIds = [ws]`, so the chat proceeds and retrieval simply returns nothing (the prompt
says "no relevant context found"). `GET /api/chat/sessions/{id}/scope` reports `ResolvedChunks`
so the UI can warn before sending.
:::

## The other public methods

| Method | Purpose |
|---|---|
| `ValidateTargetsAsync(targets)` | Used when **creating** a chat: throws `InvalidOperationException` (→ 400) if any target isn't visible. A chat can't be created against someone else's id |
| `EnsureScopeAccessibleAsync(scopeId, scopeType)` | Used when **filing** a note, scribble or document: throws `ResourceNotFoundException` (→ 404) unless the workspace or folder is yours. Otherwise a user could file a note into another user's folder and *inject* content into their chats |
| `ResolveOwningLocationAsync(type, id)` | Where an item is filed, used to pick the "owning" location under which a chat is listed |
| `ResolveOwningWorkspaceAsync(scopeId, type)` | Walks a folder's parent chain (≤ 25 hops) to its workspace |

```csharp
public async Task EnsureScopeAccessibleAsync(Guid scopeId, ScopeType scopeType, CancellationToken ct = default)
{
    var visible = scopeType switch
    {
        ScopeType.Workspace => await _workspaces.GetByIdAsync(scopeId) is not null,
        ScopeType.Folder => await _folders.GetByIdAsync(scopeId) is not null,
        _ => false
    };

    if (!visible)
        throw new ResourceNotFoundException($"{scopeType} {scopeId} not found.");
}
```

"Not found" and "not yours" return the **same 404**, so ids can't be probed for existence.

:::caution[Folder CTE connection handling]
`GetDescendantIdsAsync` and `GetAllFolderIdsInWorkspaceAsync` call `connection.OpenAsync()`
unconditionally, while `GetAncestorIdsAsync` checks `connection.State` first. Opening an
already-open `NpgsqlConnection` throws `InvalidOperationException`, and EF leaves a connection
you opened yourself open. A resolution that runs **two** of the unconditional CTEs in one
request therefore fails on the second. Examples: a chat with two workspace or folder targets, or
a folder target plus a note target with `IncludeAncestors`. In `SendMessage` that surfaces as a
misleading **404**. A single target works. Use the same `State` check in all three methods.
Details in [Folder CTEs](../../data/folder-ctes/).
:::
