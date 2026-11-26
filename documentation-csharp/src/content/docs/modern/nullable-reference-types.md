---
title: "Nullable reference types"
description: "How <Nullable>enable</Nullable> makes the compiler track null, string vs string?, the warnings you will see, default!, and the null-forgiving operator."
sidebar:
  order: 1
---

## The billion-dollar mistake, caught at compile time

`NullReferenceException` ("object reference not set to an instance of an object") is the most
common .NET crash. With `<Nullable>enable</Nullable>` (on in StudyApp and in every new project),
the compiler tracks which variables may be `null`:

```csharp
string title = "Week 3";     // promised never null
string? subtitle = null;     // may be null — the ? says so

Console.WriteLine(title.Length);      // fine
Console.WriteLine(subtitle.Length);   // ⚠ warning CS8602: Dereference of a possibly null reference
```

Fix it by checking first, and the compiler **notices the check**:

```csharp
if (subtitle is not null)
    Console.WriteLine(subtitle.Length);   // no warning: compiler knows it's not null here

Console.WriteLine(subtitle?.Length ?? 0); // or use the null operators
```

## The common warnings

| Warning | Meaning | Typical fix |
|---|---|---|
| CS8602 | Dereferencing something that might be null | Check for null, use `?.` |
| CS8618 | A non-nullable property isn't initialised by the constructor | Give it a default (`= "";`), make it `required`, or make it `string?` |
| CS8600/CS8601 | Assigning a possibly-null value to a non-nullable variable | Make the target `?` or handle null |
| CS8603 | Returning possibly-null from a non-nullable return type | Return `T?` or a non-null value |

## Initialising non-nullable properties

```csharp
public class Note
{
    public string Title { get; set; } = "";            // a safe default
    public string? Description { get; set; }           // genuinely optional
    public string Content { get; set; } = default!;    // "trust me, it will be set"
    public required string Owner { get; set; }         // caller MUST set it in the initialiser
}
```

- `= default!` is common for **EF Core entities**, where the database fills the value. The `!`
  (null-forgiving operator) silences the warning. Use it sparingly, because it's a promise the
  compiler can't check.
- `required` makes `new Note { }` without `Owner` a compile error.

## The null-forgiving operator `!`

```csharp
var user = await users.FindByEmailAsync(email);
// ... we already returned if user was null ...
SendEmail(user.Email!);     // ! : "I know Email isn't null here"
```

Use `!` only when you **know** something the compiler can't see. Each `!` is a spot where a
`NullReferenceException` can still happen.

## Nullable warnings are warnings, not errors

The program still compiles. Treat them as bugs anyway. You can make them errors with
`<WarningsAsErrors>nullable</WarningsAsErrors>` in the `.csproj`.

:::tip[Where StudyApp uses this]
StudyApp's entities mix `string Title { get; set; } = default!;` with optional `string? HeadingPath`,
`int? PageCount` and `Guid? OwnerUserId`. See [the domain model](/doc/studyapp/latest/architecture/domain-model/)
and the nullable note in [C# patterns](/doc/studyapp/latest/architecture/csharp-patterns/#nullable-reference-types).
:::

## Exercises

1. In a new project, write `string? FindTitle(int id)` returning `null` for id 0 and `"Note " + id`
   otherwise. Print the length of `FindTitle(0)` safely (0 if null).
2. Create a class `Chunk { public string Text { get; set; } }` and read the CS8618 warning. Fix it
   three different ways.
3. Explain why `string s = null!;` compiles without a warning, and why it's dangerous.

<details>
<summary>Solutions</summary>

```csharp
// 1
string? FindTitle(int id) => id == 0 ? null : $"Note {id}";
Console.WriteLine(FindTitle(0)?.Length ?? 0);   // 0
Console.WriteLine(FindTitle(7)?.Length ?? 0);   // 6

// 2 — three fixes
class Chunk1 { public string Text { get; set; } = ""; }
class Chunk2 { public string? Text { get; set; } }
class Chunk3 { public required string Text { get; set; } }
```

3. `null!` tells the compiler to treat `null` as non-null. The warning disappears, but `s.Length`
   will still crash at runtime.

</details>
