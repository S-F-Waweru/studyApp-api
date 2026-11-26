---
title: "Querying with LINQ"
description: "LINQ-to-Entities: how queries become SQL, Where/OrderBy/Select/Include, AsNoTracking, projections, what can't be translated, global query filters and raw SQL."
sidebar:
  order: 2
---

## LINQ that runs in the database

The same LINQ you learned in chapter 4 works on a `DbSet`. The difference is that EF **translates
it to SQL** and runs it in the database:

```csharp
var recent = await db.Notes
    .Where(n => n.WorkspaceId == wsId && n.Title.Contains("week"))
    .OrderByDescending(n => n.CreatedAt)
    .Take(10)
    .ToListAsync();
```

```sql
SELECT n."Id", n."Title", ...
FROM "Notes" AS n
WHERE n."WorkspaceId" = @wsId AND n."Title" LIKE '%week%'
ORDER BY n."CreatedAt" DESC
LIMIT 10
```

- The query runs when you call an **async terminal operator**: `ToListAsync`, `FirstOrDefaultAsync`,
  `CountAsync`, `AnyAsync`, `SumAsync`…
- Values like `wsId` become **SQL parameters**, so there's no SQL injection risk.

## Useful patterns

```csharp
// one row by key
var note = await db.Notes.FindAsync(id);

// first match or null
var ws = await db.Workspaces.FirstOrDefaultAsync(w => w.Name == "Kubernetes");

// related data: load the workspace AND its notes (JOIN)
var withNotes = await db.Workspaces.Include(w => w.Notes).FirstOrDefaultAsync(w => w.Id == id);

// read-only queries: skip change tracking (faster)
var titles = await db.Notes.AsNoTracking().Select(n => n.Title).ToListAsync();

// projection: fetch only the columns you need
var summaries = await db.Notes
    .Select(n => new { n.Id, n.Title, Words = n.Content.Length })
    .ToListAsync();

// "IN (...)": list.Contains(column)
var ids = new List<Guid> { a, b, c };
var some = await db.Notes.Where(n => ids.Contains(n.Id)).ToListAsync();   // WHERE "Id" = ANY(@ids)
```

:::caution[Common mistake: the missing Include]
`session.Targets` is **empty** if you load `session` without `.Include(s => s.Targets)`. EF doesn't
load related rows automatically. StudyApp's code has a comment warning about exactly this.
:::

## What EF can't translate

Only expressions EF knows how to turn into SQL are allowed inside the query:

```csharp
db.Notes.Where(n => MyCustomMethod(n.Title))     // 💥 InvalidOperationException: could not be translated
```

Either rewrite with translatable operations, or filter **after** loading (`.ToListAsync()` then
LINQ-to-objects). Only do that on small result sets.

Database-specific functions are exposed through `EF.Functions`, e.g. Postgres full-text search:
`EF.Functions.ToTsVector("english", c.ChunkText).Matches(EF.Functions.WebSearchToTsQuery("english", q))`.

## Global query filters

A **query filter** is a `WHERE` that EF adds to every query of an entity:

```csharp
modelBuilder.Entity<Note>().HasQueryFilter(n => !n.IsDeleted);          // soft delete
modelBuilder.Entity<Note>().HasQueryFilter(n => n.OwnerUserId == CurrentUserId);   // multi-tenant
```

## Raw SQL (when LINQ isn't enough)

```csharp
var count = await db.Database
    .SqlQuery<int>($"SELECT COUNT(*) AS \"Value\" FROM \"Notes\" WHERE \"WorkspaceId\" = {wsId}")
    .SingleAsync();
```

The interpolated `{wsId}` becomes a **parameter**. Raw SQL **bypasses query filters**, so use it
carefully.

:::tip[Where StudyApp uses this]
Per-user data is enforced with [global query filters](/doc/studyapp/latest/data/appdbcontext-and-ownership/#global-query-filters-ownership-in-one-place).
Vector and keyword search are [LINQ translated to pgvector and full-text SQL](/doc/studyapp/latest/retrieval/search-queries/).
Folder trees use [recursive raw SQL](/doc/studyapp/latest/data/folder-ctes/).
:::

## Exercises

1. Return the 5 newest notes of a workspace as `{ Id, Title }` objects, without tracking.
2. Return each workspace's name with its number of notes (`Select(w => new { w.Name, Count = w.Notes.Count })`).
   Look at the generated SQL by adding `options.LogTo(Console.WriteLine)` in `AddDbContext`.
3. Add a `bool IsDeleted` property and a query filter so "deleted" notes disappear from every query.
   How do you see them anyway? (Hint: `IgnoreQueryFilters()`.)

<details>
<summary>Solutions</summary>

```csharp
// 1
var newest = await db.Notes.AsNoTracking()
    .Where(n => n.WorkspaceId == wsId)
    .OrderByDescending(n => n.CreatedAt)
    .Take(5)
    .Select(n => new { n.Id, n.Title })
    .ToListAsync();

// 2
var counts = await db.Workspaces.Select(w => new { w.Name, Count = w.Notes.Count }).ToListAsync();

// 3 — in OnModelCreating
// modelBuilder.Entity<Note>().HasQueryFilter(n => !n.IsDeleted);
var all = await db.Notes.IgnoreQueryFilters().ToListAsync();
```

</details>
