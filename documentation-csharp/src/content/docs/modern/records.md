---
title: "Records"
description: "Positional records for data, value equality, immutability, with-expressions, records with extra members, and when to use a record vs a class."
sidebar:
  order: 2
---

## Data in one line

```csharp
public record NoteDto(Guid Id, string Title, string Content, DateTime CreatedAt);
```

That one line gives you:

- a constructor `new NoteDto(id, "Week 3", "…", DateTime.UtcNow)`;
- read-only properties `Id`, `Title`, `Content`, `CreatedAt` (set once, at construction);
- **value equality**: two records with the same values are `==`;
- a readable `ToString()`: `NoteDto { Id = …, Title = Week 3, … }`;
- **deconstruction**: `var (id, title, _, _) = dto;`.

```csharp
var a = new NoteDto(Guid.Empty, "A", "x", DateTime.MinValue);
var b = new NoteDto(Guid.Empty, "A", "x", DateTime.MinValue);
Console.WriteLine(a == b);    // True  (a class would print False — different objects)
Console.WriteLine(a);         // NoteDto { Id = 0000…, Title = A, Content = x, CreatedAt = … }
```

## `with`: copy with changes

Records are immutable, so you "change" one by copying:

```csharp
var renamed = a with { Title = "B" };   // a is unchanged
```

StudyApp: `result = result with { SuggestedTitle = doc.Filename };`.

## Optional parameters and extra members

```csharp
public record ScopeTarget(Guid TargetId, bool IncludeLinked = true, bool IncludeAncestors = false);

public record ScoredChunk(string Text, double Distance)
{
    public double Score => 1.0 - Distance;          // computed property
}

public record ExtractionResult(IReadOnlyList<string> Blocks, string? FailureReason = null)
{
    public static ExtractionResult Failed(string reason) => new(Array.Empty<string>(), reason);  // factory
    public bool IsEmpty => Blocks.Count == 0;
}
```

## Non-positional records with `required` / `init`

```csharp
public sealed record RetrievalFilter
{
    public required IReadOnlyList<Guid> WorkspaceIds { get; init; }
    public required IReadOnlyList<Guid> FolderIds { get; init; }
}

var filter = new RetrievalFilter { WorkspaceIds = [ws], FolderIds = [] };
```

## Record or class?

| Use a **record** for | Use a **class** for |
|---|---|
| Data that crosses a boundary: API requests and responses (DTOs), messages, events | Things with identity and behaviour that change over time |
| Results and value objects (`ScoredChunk`, `ChatTurn`) | Services (`NoteService`), EF Core entities (`Note`), controllers |

:::caution[Records and EF Core]
Don't use records for EF Core **entities**. EF tracks changes on mutable objects with identity,
and value equality confuses it. StudyApp's entities are classes, and its DTOs are records.
:::

:::tip[Where StudyApp uses this]
Every request and response type is a record: `CreateNoteRequest`, `NoteDto`, `ChatMessageDto`,
`DomainEvent`, `RetrievedSource`… See the [DTO catalogue](/doc/studyapp/latest/api/application-services/#dto-catalogue)
and [records in C# patterns](/doc/studyapp/latest/architecture/csharp-patterns/#records-for-dtos-and-value-types).
:::

## Exercises

1. Define `record ChatTurn(string Role, string Content)`. Create two equal turns and compare them
   with `==`.
2. Define `record Source(string Label, string Title, double Score)`. From one source, make a copy
   with `Label = "S2"` using `with`.
3. Add a computed property `bool IsStrong => Score >= 0.8;` to `Source` and print it.

<details>
<summary>Solutions</summary>

```csharp
var t1 = new ChatTurn("user", "hi");
var t2 = new ChatTurn("user", "hi");
Console.WriteLine(t1 == t2);              // True

var s1 = new Source("S1", "k8s.pdf", 0.83);
var s2 = s1 with { Label = "S2" };
Console.WriteLine(s2);                    // Source { Label = S2, Title = k8s.pdf, Score = 0.83, IsStrong = True }
Console.WriteLine(s2.IsStrong);

record ChatTurn(string Role, string Content);
record Source(string Label, string Title, double Score)
{
    public bool IsStrong => Score >= 0.8;
}
```

</details>
