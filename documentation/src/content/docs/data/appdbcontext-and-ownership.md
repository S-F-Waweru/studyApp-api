---
title: "AppDbContext & per-user ownership"
description: "The EF Core model configuration, global query filters that scope every query to the current user, ownership stamping on insert, system context, and the admin bypass — with the tests that prove it."
sidebar:
  order: 1
---

`StudyApp.Infrastructure/Persistence/AppDbContext.cs` does two jobs:

1. **Model configuration**: tables, keys, lengths, indexes, conversions.
2. **Multi-tenancy**: every user sees only their own rows, enforced **here, once**, rather
   than in every repository.

## The class

```csharp
public class AppDbContext : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>
{
    private readonly ICurrentUser? _currentUser;

    // currentUser is optional so design-time tooling can build the context without HTTP plumbing
    public AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser? currentUser = null) : base(options)
    {
        _currentUser = currentUser;
    }
```

- Inherits **`IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>`**, so the Identity tables
  (`AspNetUsers`, `AspNetRoles`, `AspNetUserRoles`, …) live in the same database with `Guid` keys.
- `ICurrentUser? currentUser = null`: the `dotnet ef` tools construct the context **without** a
  web host, so the dependency must be optional.

## Model configuration highlights

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    base.OnModelCreating(modelBuilder);   // Identity's own tables first — required
```

| Entity | Notable configuration | Why |
|---|---|---|
| `Workspace` | `Name` ≤ 200, `Description` ≤ 2000, `CustomInstructions` ≤ 4000; index on `OwnerUserId`; FK to `AppUser` with `Restrict` | Length limits bound prompt size; deleting a user must not silently cascade-delete their data |
| `Folder` | self-FK `ParentFolderId` with `Restrict` | "avoid cascade surprises on nested folders" |
| `Note`, `Document`, `Scribble` | `ScopeType` and `IndexStatus` stored as **string**; composite index `(OwnerUserId, ScopeId, ScopeType)` | Readable DB values; the index is **owner-first** because every scoped query also carries the owner filter |
| `Scribble.CanvasData` | `jsonb` | Native JSON storage for the Excalidraw scene |
| `NoteScribbleLink` | composite PK `(NoteId, ScribbleId)` | Pure join table |
| `VectorChunk` | `Embedding` → `vector(768)`; indexes on `SourceId`, `(ScopeId, ScopeType)`, `PipelineVersion` | Delete-by-source, scope filtering, stale scan |
| `ChatSession` | `Targets` one-to-many with **cascade** delete | Targets have no meaning without their session |
| `ChatSessionScope` | PK `(ChatSessionId, TargetType, TargetId)`; reverse index `(TargetType, TargetId)` | Idempotent targets; "which chats target this note?" |
| `ChatMessage` | `RetrievedChunkIds` → `uuid[]`; index on `ChatSessionId` | Native Postgres array |
| `RefreshToken` | unique index on `TokenHash`; index `(UserId, FamilyId)` | Lookup by hash; revoke by family |

### The InMemory provider workaround

```csharp
// the InMemory provider used by the unit tests has no vector type; Postgres is unaffected
if (!Database.IsNpgsql())
    modelBuilder.Entity<VectorChunk>().Property(v => v.Embedding)
        .HasConversion(
            v => string.Join(',', v.ToArray().Select(f => f.ToString("R", CultureInfo.InvariantCulture))),
            s => new Pgvector.Vector(s.Split(',', StringSplitOptions.None)
                .Select(f => float.Parse(f, CultureInfo.InvariantCulture)).ToArray()));
```

The EF InMemory provider can't store `Pgvector.Vector`. For tests only, it's converted to a
comma-separated string. `"R"` (round-trip) format plus invariant culture make the conversion
lossless on any machine locale.

## Global query filters: ownership in one place

```csharp
private bool OwnershipFilterDisabled =>
    OwnershipFilterSuspensions > 0 || _currentUser is null || _currentUser.IsSystemContext;

internal int OwnershipFilterSuspensions { get; set; }
private Guid? CurrentUserId => _currentUser?.UserId;
```

```csharp
private void ConfigureOwnershipFilters(ModelBuilder modelBuilder)
{
    modelBuilder.Entity<Workspace>().HasQueryFilter(w => OwnershipFilterDisabled || w.OwnerUserId == CurrentUserId);
    modelBuilder.Entity<Note>().HasQueryFilter(n => OwnershipFilterDisabled || n.OwnerUserId == CurrentUserId);
    modelBuilder.Entity<Scribble>().HasQueryFilter(s => OwnershipFilterDisabled || s.OwnerUserId == CurrentUserId);
    modelBuilder.Entity<Document>().HasQueryFilter(d => OwnershipFilterDisabled || d.OwnerUserId == CurrentUserId);
    modelBuilder.Entity<ChatSession>().HasQueryFilter(s => OwnershipFilterDisabled || s.OwnerUserId == CurrentUserId);

    // entities without their own owner column inherit it from their parent
    modelBuilder.Entity<Folder>().HasQueryFilter(f => OwnershipFilterDisabled ||
        Workspaces.Any(w => w.Id == f.WorkspaceId && w.OwnerUserId == CurrentUserId));
    modelBuilder.Entity<ChatMessage>().HasQueryFilter(m => OwnershipFilterDisabled ||
        ChatSessions.Any(s => s.Id == m.ChatSessionId && s.OwnerUserId == CurrentUserId));
    modelBuilder.Entity<ChatSessionScope>().HasQueryFilter(t => OwnershipFilterDisabled ||
        ChatSessions.Any(s => s.Id == t.ChatSessionId && s.OwnerUserId == CurrentUserId));
    modelBuilder.Entity<NoteScribbleLink>().HasQueryFilter(l => OwnershipFilterDisabled ||
        Notes.Any(n => n.Id == l.NoteId && n.OwnerUserId == CurrentUserId));
}
```

How it works:

- `HasQueryFilter(predicate)` makes EF add `WHERE <predicate>` to **every** query of that
  entity: `Find`, `Where`, `Include`, navigation loads, `Count`, `ExecuteUpdate`.
- The predicate references **instance members** (`OwnershipFilterDisabled`, `CurrentUserId`).
  The model is compiled once and shared, but EF evaluates those members **per context instance**,
  so each request sees its own user id. (Referencing a member of the `DbContext` is the
  documented way to get per-instance filter values.)
- Child entities without an owner column use an `EXISTS` subquery to their parent.

The SQL for `_context.Notes.FindAsync(id)` becomes roughly:

```sql
SELECT ... FROM "Notes" AS n
WHERE (@ownershipFilterDisabled OR n."OwnerUserId" = @currentUserId) AND n."Id" = @id
LIMIT 1
```

### The three contexts

| Situation | `_currentUser` | `IsSystemContext` | `UserId` | Result |
|---|---|---|---|---|
| Authenticated request | present | false | the `sub` | **Only that user's rows** |
| HTTP request without a valid token (should be blocked by auth anyway) | present | false | `null` | `OwnerUserId == null` matches only legacy orphan rows. Effectively **nothing** |
| Background worker / startup migration | present | **true** (no `HttpContext`) | `null` | **Filters off.** The worker processes specific ids it was told about |
| `dotnet ef` / tests without a user | `null` | — | — | Filters off |

The key safety property: **an HTTP request without a user sees nothing rather than everything.**
That's why `IsSystemContext` is defined as "no `HttpContext` at all", not "no user".

:::caution[Orphan rows and the anonymous case]
For an unauthenticated request, `CurrentUserId` is `null` and the predicate is
`OwnerUserId == null`, which **matches rows with a null owner** (created before ownership
existed). The fallback authorization policy means no anonymous request reaches a data endpoint
today, and `scripts/claim-orphaned-rows.sql` assigns such rows to an account. Run it after
upgrading an old database.
:::

## Stamping ownership on insert

```csharp
public override int SaveChanges(bool acceptAllChangesOnSuccess)
{
    StampOwnership();
    return base.SaveChanges(acceptAllChangesOnSuccess);
}

public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
{
    StampOwnership();
    return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
}

// new rows belong to whoever created them; services never set OwnerUserId themselves
private void StampOwnership()
{
    if (CurrentUserId is not { } userId) return;

    foreach (var entry in ChangeTracker.Entries<IOwnedEntity>())
    {
        if (entry.State == EntityState.Added && entry.Entity.OwnerUserId is null)
            entry.Entity.OwnerUserId = userId;
    }
}
```

- Overriding the **`bool acceptAllChangesOnSuccess`** overloads covers every public
  `SaveChanges`/`SaveChangesAsync` variant (the parameterless ones call these).
- `ChangeTracker.Entries<IOwnedEntity>()` returns tracked entities implementing the marker
  interface, which is why the interface lives in Domain.
- Only **Added** entities with **no owner yet** are stamped. An explicit owner (admin tooling,
  tests) is respected, and updates never change ownership.
- Services never touch `OwnerUserId`, so ownership can't be forgotten in a new service.

## The admin bypass

`StudyApp.Infrastructure/Persistence/OwnershipFilterBypass.cs`

```csharp
// Scoped, so it suspends the filter on this request's AppDbContext only.
public sealed class OwnershipFilterBypass : IOwnershipFilterBypass
{
    private readonly AppDbContext _context;
    public OwnershipFilterBypass(AppDbContext context) => _context = context;

    public IDisposable Suspend()
    {
        _context.OwnershipFilterSuspensions++;
        return new Resume(_context);
    }

    private sealed class Resume : IDisposable
    {
        private AppDbContext? _context;
        public Resume(AppDbContext context) => _context = context;

        public void Dispose()
        {
            if (_context is null) return; // double-dispose must not re-enable early
            _context.OwnershipFilterSuspensions--;
            _context = null;
        }
    }
}
```

Usage (admin-only re-index of everyone's stale sources):

```csharp
[Authorize(Roles = Roles.Admin)]
[HttpPost("reindex")]
public async Task<IActionResult> ReindexAll(CancellationToken ct)
{
    using var _ = _ownership.Suspend();
    return Success(new { queued = await _reindex.ReindexStaleAsync(500, ct) });
}
```

- A **counter**, not a boolean, so nested suspensions work: the filter returns only when every
  `Suspend()` has been disposed.
- **Disposable scope** (`using var _ = …`): the filter comes back automatically at the end of the
  block, even on exceptions. You can't forget to re-enable it.
- **Idempotent dispose**: disposing twice decrements once.
- `internal` setter on `OwnershipFilterSuspensions`: only Infrastructure can change it.

## What the tests prove

`StudyApp.Tests/OwnershipFilterTests.cs` runs several contexts as **different users against one
shared InMemory database** (`TestDatabase.As(userId)`):

| Test | Proves |
|---|---|
| `New_rows_are_stamped_with_their_creator` | `StampOwnership` |
| `Users_only_see_their_own_rows` | Filters on owned entities |
| `Note_scribble_links_follow_their_note` | Inherited filter on a join table |
| `Http_request_without_a_user_sees_nothing` | The fail-closed anonymous case |
| `System_context_sees_every_users_rows` | Worker behaviour |
| `Bypass_shows_everything_only_while_suspended` | `Suspend()`/dispose |
| `Explicit_owner_is_not_overwritten_on_insert` | Stamping respects explicit owners |

## The boundary of the filters

Global query filters protect **EF queries**. They do **not** protect:

- **raw SQL**: the recursive folder CTEs ([Folder CTEs](../folder-ctes/));
- **`VectorChunk`**, which has no owner column. Protected by `RetrievalFilter` instead
  ([Scope resolver](../../retrieval/scope-resolver/));
- **files on disk**: protected because file access always goes through an ownership-filtered
  `Document` lookup first.
