---
title: "Controllers"
description: "Organising endpoints into controller classes with attribute routing, [ApiController], model binding attributes, IActionResult, a shared base class and the controller → service → repository layering."
sidebar:
  order: 2
---

Minimal APIs are great for small apps. Bigger APIs (like StudyApp) group endpoints into
**controller** classes.

## A controller

```csharp
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/notes")]
public class NotesController : ControllerBase
{
    private readonly INoteService _service;

    public NotesController(INoteService service) => _service = service;   // injected

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var note = await _service.GetByIdAsync(id);
        return note is null ? NotFound() : Ok(note);
    }

    [HttpGet]
    public async Task<IActionResult> GetByScope([FromQuery] Guid scopeId) =>
        Ok(await _service.GetByScopeAsync(scopeId));

    [HttpPost]
    public async Task<IActionResult> Create(CreateNoteRequest request)
    {
        var note = await _service.CreateAsync(request);
        return CreatedAtAction(nameof(GetById), new { id = note.Id }, note);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id) =>
        await _service.DeleteAsync(id) ? NoContent() : NotFound();
}
```

Register controllers in `Program.cs`:

```csharp
builder.Services.AddControllers();
// ...
app.MapControllers();
```

| Attribute / type | Meaning |
|---|---|
| `[ApiController]` | API conventions: automatic 400 for invalid input, body binding inferred |
| `[Route("api/notes")]` | URL prefix for the class |
| `[HttpGet("{id:guid}")]` | Method + route template for one action |
| `[FromQuery]`, `[FromRoute]`, `[FromBody]`, `[FromForm]` | Where a parameter comes from (usually inferred) |
| `IActionResult` | "Some HTTP result": `Ok(x)`, `NotFound()`, `NoContent()`, `BadRequest(...)`, `StatusCode(409, ...)` |
| `ControllerBase` | Base class with those helper methods |

## Validation

With `[ApiController]`, invalid requests are rejected **before** your action runs:

```csharp
public record CreateNoteRequest(
    [property: Required, StringLength(300)] string Title,
    string Content);
```

A missing or too-long title → automatic `400` with field errors. (With nullable reference types
enabled, non-nullable `string` properties are already treated as required.)

## A shared base class

Projects often add their own base controller with helpers. StudyApp wraps every response in an
**envelope** `{ isSuccess, statusCode, data, message, errors }`:

```csharp
public abstract class ApiControllerBase : ControllerBase
{
    protected IActionResult Success<T>(T data, int statusCode = 200) =>
        statusCode == 204 ? NoContent() : StatusCode(statusCode, ApiResponse<T>.Success(data, statusCode));

    protected IActionResult Fail(int statusCode, string message) =>
        StatusCode(statusCode, ApiResponse<object>.Fail(statusCode, message));
}

public class NotesController : ApiControllerBase { /* return Success(note) / Fail(404, "Note not found") */ }
```

## Keep controllers thin

```mermaid
flowchart LR
    C["Controller<br/>HTTP in/out"] --> S["Service<br/>business rules"] --> R["Repository<br/>database access"] --> D[("Database")]
```

- **Controller:** read the request, call **one** service method, turn the result into a status code.
- **Service:** the actual logic (validation, ownership checks, publishing events).
- **Repository:** queries.

That makes the logic testable without HTTP, and the HTTP layer boring, which is good.

:::tip[Where StudyApp uses this]
[Controllers, function by function](/doc/studyapp/latest/api/controllers/) and
[The response envelope](/doc/studyapp/latest/api/envelope-and-errors/).
:::

## Exercises

1. Convert your minimal-API notes app into a `NotesController`, with the list stored in a
   singleton `NoteStore` service injected into the controller.
2. Add `[Required]` and `[StringLength(50)]` to the title and send an empty title. Inspect the 400 body.
3. Move the logic into a `NoteService` so the controller only calls it.

<details>
<summary>Solutions</summary>

```csharp
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddSingleton<NoteStore>();
builder.Services.AddScoped<NoteService>();
var app = builder.Build();
app.MapControllers();
app.Run();

public record Note(Guid Id, string Title, string Content);
public record CreateNoteRequest([property: Required, StringLength(50)] string Title, string Content);

public class NoteStore { public List<Note> Notes { get; } = new(); }

// 3 — the logic lives in a service
public class NoteService(NoteStore store)
{
    public IReadOnlyList<Note> GetAll() => store.Notes;
    public Note Create(CreateNoteRequest request)
    {
        var note = new Note(Guid.NewGuid(), request.Title, request.Content);
        store.Notes.Add(note);
        return note;
    }
}

[ApiController]
[Route("api/notes")]
public class NotesController(NoteService service) : ControllerBase
{
    [HttpGet]
    public IActionResult GetAll() => Ok(service.GetAll());

    [HttpPost]
    public IActionResult Create(CreateNoteRequest request)
    {
        var note = service.Create(request);
        return Created($"/api/notes/{note.Id}", note);
    }
}
```

Exercise 2: an empty title returns `400` with a body like
`{ "errors": { "Title": ["The Title field is required."] }, "status": 400, … }` (the standard
`ValidationProblemDetails`; StudyApp replaces it with its own envelope).

</details>
