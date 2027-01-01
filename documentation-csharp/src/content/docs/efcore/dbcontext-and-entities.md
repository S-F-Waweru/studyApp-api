---
title: "DbContext & entities"
description: "What an ORM is, running Postgres in Docker, entity classes, DbContext and DbSet, configuring with OnModelCreating, registering with AddDbContext, and saving data."
sidebar:
  order: 1
---

## What EF Core does

A database stores **tables and rows**, and your code works with **objects**. **Entity Framework
Core** (EF Core) is an **ORM** (object-relational mapper): it maps classes to tables and turns your
LINQ queries into SQL.

```mermaid
flowchart LR
    C["C# objects<br/>Note { Title, Content }"] <-- "EF Core" --> T[("SQL table<br/>Notes(Id, Title, Content)")]
```

## Start a database

```bash
docker run -d --name learn-pg -e POSTGRES_PASSWORD=postgres -p 5434:5432 postgres:17
```

## A project with EF Core + Postgres

```bash
dotnet new web -n NotesDb && cd NotesDb
dotnet add package Npgsql.EntityFrameworkCore.PostgreSQL
dotnet add package Microsoft.EntityFrameworkCore.Design
dotnet tool install --global dotnet-ef          # the `dotnet ef` command, once per machine
```

## Entities

An **entity** is a plain class that maps to a table:

```csharp
public class Workspace
{
    public Guid Id { get; set; } = Guid.NewGuid();      // "Id" → primary key by convention
    public string Name { get; set; } = default!;
    public List<Note> Notes { get; set; } = new();      // navigation: one workspace, many notes
}

public class Note
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }               // foreign key by convention
    public string Title { get; set; } = default!;
    public string Content { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
```

## The DbContext

```csharp
using Microsoft.EntityFrameworkCore;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Workspace> Workspaces => Set<Workspace>();   // the Workspaces table
    public DbSet<Note> Notes => Set<Note>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Workspace>(entity =>
        {
            entity.Property(w => w.Name).IsRequired().HasMaxLength(200);
        });

        modelBuilder.Entity<Note>(entity =>
        {
            entity.Property(n => n.Title).IsRequired().HasMaxLength(300);
            entity.HasIndex(n => n.WorkspaceId);
        });
    }
}
```

- `DbContext` is your **session** with the database: it queries, tracks changes, and saves.
- `DbSet<T>` represents a table you can query with LINQ.
- `OnModelCreating` configures details the conventions can't guess (lengths, indexes, column types).

Register it in `Program.cs`:

```csharp
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql("Host=localhost;Port=5434;Database=notes;Username=postgres;Password=postgres"));
```

`AddDbContext` registers it as **scoped**, one per HTTP request (see
[Dependency injection](../../dotnet/dependency-injection/)).

## Saving data

```csharp
app.MapPost("/workspaces", async (string name, AppDbContext db) =>
{
    var ws = new Workspace { Name = name };
    db.Workspaces.Add(ws);           // tracked as "Added"
    await db.SaveChangesAsync();     // INSERT INTO "Workspaces" ...
    return Results.Created($"/workspaces/{ws.Id}", ws);
});

app.MapPut("/notes/{id:guid}", async (Guid id, string title, AppDbContext db) =>
{
    var note = await db.Notes.FindAsync(id);   // tracked
    if (note is null) return Results.NotFound();
    note.Title = title;                        // EF notices the change
    await db.SaveChangesAsync();               // UPDATE "Notes" SET "Title" = ... WHERE "Id" = ...
    return Results.NoContent();
});

app.MapDelete("/notes/{id:guid}", async (Guid id, AppDbContext db) =>
{
    var note = await db.Notes.FindAsync(id);
    if (note is null) return Results.NotFound();
    db.Notes.Remove(note);
    await db.SaveChangesAsync();               // DELETE
    return Results.NoContent();
});
```

**Change tracking**: entities loaded through a context are watched. `SaveChangesAsync` writes all
pending inserts, updates and deletes **in one transaction**.

:::tip[Where StudyApp uses this]
[AppDbContext & ownership](/doc/studyapp/latest/data/appdbcontext-and-ownership/) is a larger
version of this context, which also filters every query by the current user.
[Repositories](/doc/studyapp/latest/data/repositories/) wrap the `Add`/`Find`/`SaveChanges` calls.
:::

## Exercises

(Create the tables with a migration first. See [Migrations](../migrations/).)

1. Add a `POST /workspaces/{id}/notes` endpoint that creates a note in a workspace (404 if the
   workspace doesn't exist).
2. Add `string? Description` (max 2,000) to `Workspace` and configure it in `OnModelCreating`.
3. Explain what happens if you change `note.Title` but forget `SaveChangesAsync()`.

<details>
<summary>Solutions</summary>

```csharp
app.MapPost("/workspaces/{id:guid}/notes", async (Guid id, CreateNote input, AppDbContext db) =>
{
    if (await db.Workspaces.FindAsync(id) is null) return Results.NotFound();
    var note = new Note { WorkspaceId = id, Title = input.Title, Content = input.Content };
    db.Notes.Add(note);
    await db.SaveChangesAsync();
    return Results.Created($"/notes/{note.Id}", note);
});
record CreateNote(string Title, string Content);

// 2: in OnModelCreating
// entity.Property(w => w.Description).HasMaxLength(2000);
```

3. Nothing is written. The change lives only in memory and is lost when the context is disposed at
   the end of the request.

</details>
