---
title: "Generics"
description: "Type parameters on classes and methods, why List<T> is type-safe, constraints, and reading generic signatures like ApiResponse<T> and Task<T>."
sidebar:
  order: 5
---

## The problem generics solve

Without generics you'd need a `StringList`, an `IntList`, a `NoteList`… or one list of `object`
that loses type safety. **Generics** let you write a type once, with a placeholder `T`:

```csharp
List<string> names = new();       // only strings
List<Note> notes = new();         // only notes
names.Add(42);                    // error at compile time — not a string
```

`T` is a **type parameter**. `List<string>` is a list with `T = string`.

## Writing a generic type

```csharp
public record ApiResponse<T>(bool IsSuccess, int StatusCode, T? Data, string? Message = null)
{
    public static ApiResponse<T> Success(T data, int statusCode = 200) => new(true, statusCode, data);
    public static ApiResponse<T> Fail(int statusCode, string message) => new(false, statusCode, default, message);
}

var ok = ApiResponse<NoteDto>.Success(dto);       // Data is a NoteDto
var err = ApiResponse<object>.Fail(404, "Note not found");
```

This is StudyApp's real response envelope: one type that wraps **any** payload.

## Generic methods

```csharp
static T FirstOrFallback<T>(List<T> items, T fallback) => items.Count > 0 ? items[0] : fallback;

FirstOrFallback(new List<int> { 3, 4 }, 0);    // T inferred as int → 3
FirstOrFallback(new List<string>(), "none");    // T = string → "none"
```

The compiler usually **infers** `T` from the arguments.

## Constraints

```csharp
static T Largest<T>(T a, T b) where T : IComparable<T> =>
    a.CompareTo(b) >= 0 ? a : b;

public class Repository<TEntity> where TEntity : class { /* ... */ }
```

`where T : …` restricts what `T` may be, so you can use its members (`CompareTo`). Common
constraints: `class`, `struct`, `new()` (has a parameterless constructor), or an interface or base
class.

## Reading generic signatures

You'll meet these constantly. Read `<…>` as "of":

| Signature | Read as |
|---|---|
| `List<Note>` | list of notes |
| `Dictionary<Guid, int>` | dictionary from Guid to int |
| `Task<string>` | a task that will produce a string (chapter 6) |
| `IEnumerable<ScoredChunk>` | a sequence of scored chunks |
| `ILogger<NoteService>` | a logger categorised by `NoteService` |
| `DbSet<Note>` | the Notes table (chapter 9) |
| `ApiResponse<List<NoteDto>>` | an envelope whose data is a list of note DTOs |

:::tip[Where StudyApp uses this]
[The response envelope](/doc/studyapp/latest/api/envelope-and-errors/) is `ApiResponse<T>`, and
the Angular side mirrors it as `ApiResponse<T>` in TypeScript.
:::

## Exercises

1. Write a generic `record Page<T>(List<T> Items, int Total)` and create a `Page<string>`.
2. Write `static void PrintAll<T>(IEnumerable<T> items)` that prints each item on its own line.
3. Write `static T Clamp<T>(T value, T min, T max) where T : IComparable<T>` and test it with ints
   and doubles.

<details>
<summary>Solutions</summary>

```csharp
var page = new Page<string>(["a", "b"], 10);
Console.WriteLine(page);

static void PrintAll<T>(IEnumerable<T> items) { foreach (var i in items) Console.WriteLine(i); }
PrintAll(new[] { 1, 2, 3 });

static T Clamp<T>(T value, T min, T max) where T : IComparable<T> =>
    value.CompareTo(min) < 0 ? min : value.CompareTo(max) > 0 ? max : value;
Console.WriteLine(Clamp(15, 0, 10));     // 10
Console.WriteLine(Clamp(0.3, 0.5, 1.0)); // 0.5

record Page<T>(List<T> Items, int Total);
```

</details>
