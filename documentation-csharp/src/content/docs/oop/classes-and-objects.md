---
title: "Classes & objects"
description: "Defining classes with fields, properties, constructors and methods; creating objects with new and object initialisers; this; static members."
sidebar:
  order: 1
---

## A class is a blueprint, an object is a thing built from it

```csharp
public class Note
{
    // properties: data the object holds
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // a method: behaviour
    public int WordCount() => Content.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
}

var note = new Note { Title = "Week 3", Content = "Pods talk to services" };   // create an object
Console.WriteLine(note.WordCount());   // 4
Console.WriteLine(note.Id);            // a fresh GUID
```

- `new Note { ... }` calls the constructor, then sets properties with an **object initialiser**.
- `= Guid.NewGuid();` after a property is a **default value**, applied to every new object.

That's very close to StudyApp's real `Note` entity.

:::caution[Where to put classes in Program.cs]
With top-level statements, **all statements must come first** and type declarations (`class`,
`interface`, `enum`, `record`) **after** them. Otherwise you get error CS8803. The examples
here show the class first for readability. When running them, move the `var note = …` lines to
the top, or (better) put each class in its own file, e.g. `Note.cs`.
:::

## Properties vs. fields

```csharp
public class Counter
{
    private int _count;                      // field: raw storage, usually private

    public int Count => _count;              // read-only property (computed)
    public string Name { get; set; } = "";   // auto-property: the compiler creates the field
    public DateTime Created { get; } = DateTime.UtcNow;   // get-only: set once
    public string Label { get; init; } = ""; // init: settable only during construction

    public void Increment() => _count++;
}
```

**Rule of thumb:** fields are private implementation details, and properties are the public
face of a class. StudyApp names private fields with `_camelCase` (`_repository`, `_logger`).

## Constructors

A constructor runs when an object is created. It's how a class receives what it **needs**:

```csharp
public class NoteService
{
    private readonly INoteRepository _repository;

    public NoteService(INoteRepository repository)    // constructor
    {
        _repository = repository;
    }
}
```

`readonly` means the field can only be assigned in the constructor. This pattern (dependencies
passed into the constructor and stored in `readonly` fields) is **dependency injection**, and
it's how every StudyApp service is written (chapter 7).

Short forms you'll also see:

```csharp
public OllamaChatProvider(IHttpClientFactory factory) => _factory = factory;   // expression-bodied

public class Embedder(HttpClient http)       // primary constructor (C# 12): parameters usable in the whole class
{
    public Task<string> PingAsync() => http.GetStringAsync("/");
}
```

## `this`

`this` refers to the current object. You mostly see it when a parameter has the same name as
a member: `this.name = name;`.

## `static`: belongs to the class, not to an object

```csharp
public static class ExtractionPipeline
{
    public const int Version = 3;
    public static int EstimateTokens(string text) => Math.Max(1, text.Length / 4);
}

ExtractionPipeline.EstimateTokens("hello");   // no `new` needed
```

A `static class` can't be instantiated and is used for helpers and constants. `Math`,
`Console` and `File` are static classes too.

:::caution[Common mistake: NullReferenceException]
```csharp
Note? note = null;
Console.WriteLine(note.Title);   // 💥 NullReferenceException at runtime
```
A variable of a class type can hold `null`, meaning "no object". Chapter 3's nullable
reference types help the compiler warn you before this happens.
:::

:::tip[Where StudyApp uses this]
Every entity in [the domain model](/doc/studyapp/latest/architecture/domain-model/) is a class
with auto-properties and default values, and every service in
[CRUD services](/doc/studyapp/latest/api/application-services/) gets its dependencies through
its constructor.
:::

## Exercises

1. Write a `Workspace` class with `Id` (Guid, default new), `Name`, nullable `Description`
   (`string?`) and a method `Summary()` returning `"Name — Description"` or just `"Name"`.
2. Write a `Stopwatch`-like class `TokenBudget` with a constructor taking `int max`, a method
   `bool TryUse(int tokens)` that adds tokens only if they fit, and a read-only `Used` property.
3. Create two `Workspace` objects and print their summaries.

<details>
<summary>Solutions</summary>

```csharp
// Program.cs — top-level statements first
var a = new Workspace { Name = "Kubernetes", Description = "CKA prep" };
var b = new Workspace { Name = "Databases" };
Console.WriteLine(a.Summary());
Console.WriteLine(b.Summary());

var budget = new TokenBudget(6000);
Console.WriteLine(budget.TryUse(5000)); // True
Console.WriteLine(budget.TryUse(2000)); // False
Console.WriteLine(budget.Used);         // 5000

// ---- types go BELOW the top-level statements (or in their own files) ----
public class Workspace
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string? Description { get; set; }

    public string Summary() => Description is null ? Name : $"{Name} — {Description}";
}

public class TokenBudget
{
    private readonly int _max;
    public int Used { get; private set; }

    public TokenBudget(int max) => _max = max;

    public bool TryUse(int tokens)
    {
        if (Used + tokens > _max) return false;
        Used += tokens;
        return true;
    }
}
```

</details>
