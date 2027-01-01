---
title: "Tuples, ranges, collection expressions & extension methods"
description: "Small modern features you will meet constantly — returning tuples and deconstructing them, ^ and .. ranges, collection expressions, and writing extension methods."
sidebar:
  order: 4
---

## Tuples: several values without a class

```csharp
static (int Words, int Chars) Count(string text) =>
    (text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length, text.Length);

var result = Count("pods talk to services");
Console.WriteLine(result.Words);          // named elements

var (words, chars) = Count("hello world"); // deconstruction into two variables
var (_, onlyChars) = Count("hi");          // _ discards a value you don't need
```

StudyApp: `(string Token, DateTime ExpiresAtUtc) CreateAccessToken(...)`,
`var (stream, contentType, filename) = result.Value;`, `foreach (var (spec, index) in ...)`.

Use tuples for **private or local** results. For public APIs, a record is clearer.

## Indices and ranges

```csharp
string key = "sk-abcdef1234";
key[^1];        // '4'          — ^1 = last element
key[^4..];      // "1234"       — from the 4th-from-last to the end
key[..2];       // "sk"         — first 2
key[3..9];      // "abcdef"     — from index 3 up to (not including) 9

int[] numbers = { 1, 2, 3, 4, 5 };
int[] middle = numbers[1..^1];   // { 2, 3, 4 }
```

StudyApp masks API keys with `$"••••{key[^4..]}"` and names images with `hash[..12]`.

## Collection expressions

```csharp
int[] a = [1, 2, 3];
List<string> names = ["Amina", "Brian"];
string[] empty = [];
int[] both = [.. a, 4, 5];            // spread: 1, 2, 3, 4, 5

var proxies = config.Get<string[]>() ?? [];    // StudyApp style: empty fallback
```

## Extension methods: "add" methods to existing types

```csharp
public static class StringExtensions
{
    public static string Truncate(this string value, int max) =>
        value.Length <= max ? value : value[..max] + "…";
}

"A very long chunk of text".Truncate(10);   // "A very lon…"
```

The `this` before the first parameter makes it callable **as if** it were an instance method.
It must live in a `static class`. **LINQ is built entirely from extension methods**
(`.Where()`, `.Select()`, chapter 4), and so is ASP.NET Core setup (`builder.Services.AddDbContext(...)`).

StudyApp has its own:

```csharp
public static class AiModelConfigExtensions
{
    public static ChatModelConfig ToChatConfig(this AiSettings s) =>
        new(s.ChatProvider, s.ChatBaseUrl, s.ChatApiKey, s.ChatModel);
}
// usage: var config = settings.ToChatConfig();
```

:::tip[Where StudyApp uses this]
[C# patterns used throughout](/doc/studyapp/latest/architecture/csharp-patterns/) lists ranges,
collection expressions, raw strings and more, each with a StudyApp line.
:::

## Exercises

1. Write `static (double Min, double Max) Range(double[] values)` and deconstruct the result.
2. From `string hash = "A1B2C3D4E5F6A7B8"`, print its first 12 and last 4 characters with ranges.
3. Write an extension method `bool IsBlank(this string? s)` that returns true for null or
   whitespace, and use it.

<details>
<summary>Solutions</summary>

```csharp
static (double Min, double Max) Range(double[] values) => (values.Min(), values.Max());
var (min, max) = Range([0.3, 0.9, 0.55]);
Console.WriteLine($"{min} – {max}");

string hash = "A1B2C3D4E5F6A7B8";
Console.WriteLine(hash[..12]);   // A1B2C3D4E5F6
Console.WriteLine(hash[^4..]);   // A7B8

string? s = "   ";
Console.WriteLine(s.IsBlank());  // True

static class StringExt
{
    public static bool IsBlank(this string? s) => string.IsNullOrWhiteSpace(s);
}
```

</details>
