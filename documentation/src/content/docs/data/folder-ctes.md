---
title: "Recursive folder CTEs"
description: "How Postgres WITH RECURSIVE walks the folder tree down and up, why it is raw ADO.NET, why it bypasses ownership filters safely, and the connection-handling bug to fix."
sidebar:
  order: 3
---

Folders form a tree (`ParentFolderId`). "Everything under this folder" needs a **recursive
query**, which LINQ can't express. `FolderRepository` uses Postgres `WITH RECURSIVE` through
raw ADO.NET.

## Recursive CTEs in 30 seconds

```sql
WITH RECURSIVE descendants AS (
    SELECT "Id" FROM "Folders" WHERE "Id" = @folderId          -- anchor: the start row
    UNION ALL
    SELECT f."Id" FROM "Folders" f
    INNER JOIN descendants d ON f."ParentFolderId" = d."Id"    -- recursive step: children of what we have
)
SELECT "Id" FROM descendants;
```

Postgres evaluates the **anchor**, then repeatedly runs the **recursive step** against the rows
produced by the previous iteration, until a step returns no rows. The result is the union of
all iterations: the folder and every descendant at any depth, in one round-trip.

```mermaid
flowchart TB
    A["A (anchor)"] --> B["B (iteration 1)"]
    A --> C["C (iteration 1)"]
    B --> D["D (iteration 2)"]
    D --> E["E (iteration 3)"]
```

## The three queries

| Method | Anchor | Step | Returns |
|---|---|---|---|
| `GetDescendantIdsAsync(folderId)` | the folder | children of the current set | folder + all descendants |
| `GetAllFolderIdsInWorkspaceAsync(workspaceId)` | root folders of the workspace (`ParentFolderId IS NULL`) | children | every folder in the workspace |
| `GetAncestorIdsAsync(folderId)` | the folder (with its `ParentFolderId`) | the **parent** of the current row (`f."Id" = a."ParentFolderId"`) | folder + all ancestors |

## The ADO.NET code

```csharp
public async Task<IEnumerable<Guid>> GetDescendantIdsAsync(Guid folderId)
{
    const string sql = @"
        WITH RECURSIVE descendants AS (
        SELECT ""Id"" FROM ""Folders"" WHERE ""Id"" =  @folderId
        UNION ALL
        SELECT f.""Id"" FROM ""Folders"" f
        INNER JOIN descendants d ON f.""ParentFolderId"" = d.""Id""
        )
        SELECT ""Id"" FROM descendants;
    ";

    var connections = _context.Database.GetDbConnection();
    await connections.OpenAsync();

    await using var command = connections.CreateCommand();
    command.CommandText = sql;

    var param = command.CreateParameter();
    param.ParameterName = "@folderId";
    param.Value = folderId;
    command.Parameters.Add(param);

    var ids = new List<Guid>();
    await using var reader = await command.ExecuteReaderAsync();
    while (await reader.ReadAsync())
        ids.Add(reader.GetGuid(0));

    return ids;
}
```

| Line | Explanation |
|---|---|
| `@"... ""Id"" ..."` | Verbatim string: `""` is an escaped quote. Postgres needs double quotes around EF's PascalCase identifiers |
| `GetDbConnection()` | The `NpgsqlConnection` underneath the `DbContext`, shared with EF |
| `OpenAsync()` | Opens it manually. **EF won't close a connection you opened** |
| `CreateParameter` + `@folderId` | A real bind parameter. Never string-concatenate ids into SQL |
| `ExecuteReaderAsync` / `GetGuid(0)` | Stream rows and read column 0 as a `Guid` |

`GetAncestorIdsAsync` is the same, but uses a C# 11 **raw string literal** (`"""…"""`, no quote
escaping) and guards the open:

```csharp
var connection = _context.Database.GetDbConnection();
if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync();
```

:::caution[Bug: opening an already-open connection]
`GetDescendantIdsAsync` and `GetAllFolderIdsInWorkspaceAsync` open **unconditionally**. After the
first call, the connection stays open for the rest of the request, so a **second** unconditional
call throws `InvalidOperationException: Connection already open`. `ScopeResolver` makes several
of these calls for multi-target chats. Fix: use the same `State` check in all three methods,
or use EF's `SqlQuery`:

```csharp
// EF Core 8+: scalar raw SQL with EF managing the connection
return await _context.Database
    .SqlQuery<Guid>($"""
        WITH RECURSIVE descendants AS (
            SELECT "Id" AS "Value" FROM "Folders" WHERE "Id" = {folderId}
            UNION ALL
            SELECT f."Id" FROM "Folders" f JOIN descendants d ON f."ParentFolderId" = d."Value"
        )
        SELECT "Value" FROM descendants
        """)
    .ToListAsync();
```

`SqlQuery<T>` with an **interpolated** string turns `{folderId}` into a parameter (not string
concatenation), and EF opens and closes the connection itself. For scalar results the column
must be named `Value`.
:::

## Why raw SQL is safe here (the rules)

Raw SQL **bypasses global query filters**: these CTEs would happily return another user's folder
ids if given one. They're safe because of two rules:

1. **Every entry point is pre-checked.** `ScopeResolver` only calls a CTE with a folder or
   workspace id that already passed an ownership-filtered `GetByIdAsync`. The comment on the
   CTE calls says exactly this.
2. **Trees can't cross owners.** `FolderService.CreateAsync` rejects a parent in a different
   workspace:

```csharp
// the parent must live in the same workspace: the descendant CTEs walk ParentFolderId
// without an owner check, so a cross-workspace parent would leak folders between users
if (request.ParentFolderId is { } parentId &&
    (await _repository.GetByIdAsync(parentId) is not { } parent || parent.WorkspaceId != request.WorkspaceId))
    throw new ResourceNotFoundException($"Parent folder {parentId} not found in workspace {request.WorkspaceId}.");
```

Starting inside your own tree and walking `ParentFolderId` links can therefore only ever reach
your own folders. `ScopeOwnershipTests.A_folder_parent_must_be_in_the_same_workspace` covers rule 2.

:::caution[`GET /api/folders/{id}/descendants`]
`FolderService.GetDescendantScopeIdsAsync` calls the CTE **directly with the route id**,
without a filtered lookup first. Any authenticated user can pass another user's folder id and get
back the ids of its sub-folders. Only ids leak, no content (every content lookup is filtered),
but it breaks rule 1. Check `GetByIdAsync(id)` first and return 404 if it's null.
:::
