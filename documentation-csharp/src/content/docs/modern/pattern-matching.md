---
title: "Pattern matching & switch expressions"
description: "is patterns, null checks with is { } x, property patterns, relational and logical patterns, and switch expressions — the most common style in StudyApp's code."
sidebar:
  order: 3
---

## `is` with a type

```csharp
object value = "hello";

if (value is string text)          // test AND convert in one step
    Console.WriteLine(text.Length);
```

## Null checks the modern way

```csharp
if (user is null) return;            // clearer than user == null
if (user is not null) { /* ... */ }

// "is not { } x": null check + capture into a non-nullable variable
if (_currentUser.UserId is not { } userId)
    return Fail(401, "Invalid token subject.");
// from here on, userId is a Guid (not Guid?)
```

`{ }` is an **empty property pattern**: "any non-null object". This idiom is all over
StudyApp's controllers and services.

## Property patterns

```csharp
if (bytes is { Length: > 0 })                       // not null AND Length > 0
    Save(bytes);

if (order is { Status: "Paid", Total: >= 1000 })    // several properties at once
    Console.WriteLine("Big paid order");
```

## Relational and logical patterns

```csharp
string Grade(double score) => score switch
{
    >= 0.8 => "strong",
    >= 0.55 and < 0.8 => "relevant",
    < 0 or > 1 => "invalid",
    _ => "weak"                       // _ = anything else (discard)
};

if (status is IndexStatus.Indexed or IndexStatus.Unchanged) { /* ... */ }
```

## Switch expressions

A compact `switch` that **produces a value**. Each arm is `pattern => result`:

```csharp
static string ExtensionFor(string contentType) => contentType switch
{
    "image/png" => ".png",
    "image/jpeg" or "image/jpg" => ".jpg",
    "image/webp" => ".webp",
    _ => ".bin"
};
```

Switching on **types and properties**:

```csharp
var message = result switch
{
    { Tokens: { } tokens } => $"Welcome! token expires {tokens.ExpiresAtUtc}",
    { Failure: LoginFailure.EmailNotConfirmed } => "Confirm your email first",
    _ => "Invalid email or password"
};
```

That's StudyApp's login endpoint, almost word for word.

:::caution[Common mistake]
A switch expression must cover every case. If none matches at runtime, it throws
`SwitchExpressionException`. Always end with `_ =>` unless the compiler can prove every case is
handled.
:::

:::tip[Where StudyApp uses this]
[FileTypeDetector](/doc/studyapp/latest/indexing/extraction/#filetypedetector-magic-bytes-first)
dispatches on file types with a switch expression. `TextExtractor.ExtractAsync` dispatches on
`"note" | "scribble" | "document"`. The [login action](/doc/studyapp/latest/api/controllers/#authcontroller)
switches on a result object.
:::

## Exercises

1. Write `string Kind(string fileName)` using a switch expression on
   `Path.GetExtension(fileName).ToLowerInvariant()`: pdf → "PDF", docx/pptx → "Office",
   md/txt → "Text", anything else → "Unsupported".
2. Rewrite `if (x != null && x.Length > 0)` using a property pattern.
3. Given `object o`, print `"number"` for `int` or `double`, `"text"` for `string`, `"nothing"` for
   null, and `"other"` otherwise, with one switch expression.

<details>
<summary>Solutions</summary>

```csharp
static string Kind(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
{
    ".pdf" => "PDF",
    ".docx" or ".pptx" => "Office",
    ".md" or ".txt" => "Text",
    _ => "Unsupported"
};

// 2
// if (x is { Length: > 0 }) { ... }

// 3
static string Describe(object? o) => o switch
{
    int or double => "number",
    string => "text",
    null => "nothing",
    _ => "other"
};
```

</details>
