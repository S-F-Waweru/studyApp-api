---
title: "Your first web API"
description: "HTTP basics, a minimal API with MapGet/MapPost, routing and route parameters, query strings, JSON bodies, status codes with Results, and testing with curl and .http files."
sidebar:
  order: 1
---

## HTTP in one table

A web API answers **requests** with **responses**:

| Part | Example |
|---|---|
| Method | `GET` read · `POST` create · `PUT` replace/update · `DELETE` remove |
| URL | `http://localhost:5031/api/notes/3f1c…?scopeType=Folder` |
| Headers | `Content-Type: application/json`, `Authorization: Bearer eyJ…` |
| Body | `{ "title": "Week 3", "content": "…" }` |
| Status code | `200 OK`, `201 Created`, `204 No Content`, `400 Bad Request`, `401 Unauthorized`, `403 Forbidden`, `404 Not Found`, `409 Conflict`, `429 Too Many Requests`, `500 Internal Server Error` |

## A minimal API

```bash
dotnet new web -n NotesApi
cd NotesApi
```

Replace `Program.cs`:

```csharp
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var notes = new List<Note>();     // in-memory "database" for now

app.MapGet("/api/notes", () => notes);

app.MapGet("/api/notes/{id:guid}", (Guid id) =>
    notes.FirstOrDefault(n => n.Id == id) is { } note
        ? Results.Ok(note)
        : Results.NotFound());

app.MapPost("/api/notes", (CreateNoteRequest request) =>
{
    var note = new Note(Guid.NewGuid(), request.Title, request.Content);
    notes.Add(note);
    return Results.Created($"/api/notes/{note.Id}", note);
});

app.MapDelete("/api/notes/{id:guid}", (Guid id) =>
    notes.RemoveAll(n => n.Id == id) > 0 ? Results.NoContent() : Results.NotFound());

app.Run();

record Note(Guid Id, string Title, string Content);
record CreateNoteRequest(string Title, string Content);
```

Run `dotnet run` and note the URL it prints (for example `http://localhost:5000`).

## How a request finds your code

| Piece | Example | Meaning |
|---|---|---|
| Route template | `/api/notes/{id:guid}` | `{id}` is a **route parameter**, and `:guid` a **constraint** (non-GUIDs don't match → 404) |
| Parameter binding | `(Guid id)` | Taken from the route because the names match |
| Query string | `(string? search)` with `/api/notes?search=pods` | Simple types not in the route come from the query |
| Body | `(CreateNoteRequest request)` | Complex types are read from the JSON body |
| Services | `(ILogger<Program> logger)` | Registered services are injected |

ASP.NET Core automatically converts JSON ↔ C# (camelCase in JSON, PascalCase in C#).

## Testing your API

```bash
curl -s http://localhost:5000/api/notes
curl -s -X POST http://localhost:5000/api/notes -H "Content-Type: application/json" \
     -d '{"title":"Week 3","content":"Pods talk to services"}'
```

Or create `notes.http` (VS Code REST Client, Rider and Visual Studio run it):

```http
### create
POST http://localhost:5000/api/notes
Content-Type: application/json

{ "title": "Week 3", "content": "Pods talk to services" }

### list
GET http://localhost:5000/api/notes
```

StudyApp has `StudyApp.Api.http` for the same purpose, plus a browser UI (Scalar) at `/scalar`.

:::tip[Where StudyApp uses this]
[Endpoint reference](/doc/studyapp/latest/api/endpoint-reference/) lists every route, method and
status code StudyApp exposes. It's the same building blocks at a larger scale.
:::

## Exercises

1. Add `PUT /api/notes/{id}` that replaces a note's title and content (204 or 404).
2. Add `GET /api/notes/search?q=pods` returning notes whose content contains `q`, case-insensitively.
3. Return `400` with a message when `Title` is empty in POST: `Results.BadRequest("Title is required")`.

<details>
<summary>Solutions</summary>

```csharp
app.MapPut("/api/notes/{id:guid}", (Guid id, CreateNoteRequest request) =>
{
    var index = notes.FindIndex(n => n.Id == id);
    if (index < 0) return Results.NotFound();
    notes[index] = notes[index] with { Title = request.Title, Content = request.Content };
    return Results.NoContent();
});

app.MapGet("/api/notes/search", (string q) =>
    notes.Where(n => n.Content.Contains(q, StringComparison.OrdinalIgnoreCase)));

app.MapPost("/api/notes", (CreateNoteRequest request) =>
{
    if (string.IsNullOrWhiteSpace(request.Title)) return Results.BadRequest("Title is required");
    var note = new Note(Guid.NewGuid(), request.Title, request.Content);
    notes.Add(note);
    return Results.Created($"/api/notes/{note.Id}", note);
});
```

Register `/api/notes/search` before (or alongside) `/api/notes/{id:guid}`. The `:guid` constraint
already stops `"search"` from matching the id route.

</details>
