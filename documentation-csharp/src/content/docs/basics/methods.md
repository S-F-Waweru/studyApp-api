---
title: "Methods"
description: "Writing and calling methods: parameters, return values, void, optional and named arguments, overloading, expression-bodied methods, out parameters, and local functions."
sidebar:
  order: 4
---

## Why methods

A **method** is a named, reusable block of code. It takes inputs (**parameters**), and may
return an output.

```csharp
static int EstimateTokens(string text)
{
    return Math.Max(1, text.Length / 4);
}

int tokens = EstimateTokens("How do Services route traffic?");   // calling it
Console.WriteLine(tokens);  // 7
```

Anatomy: `static` · **return type** `int` · **name** `EstimateTokens` · **parameters**
`(string text)` · **body** `{ … }`.

`void` means the method returns nothing:

```csharp
static void PrintHeader(string title)
{
    Console.WriteLine($"=== {title} ===");
}
```

## Expression-bodied methods

A method whose body is a single expression can use `=>`:

```csharp
static int EstimateTokens(string text) => Math.Max(1, text.Length / 4);
```

This is *exactly* how StudyApp writes it (`ExtractionPipeline.EstimateTokens`).

## Optional and named arguments

```csharp
static string Chunk(string text, int maxSize = 800, int overlap = 100) =>
    $"{text.Length} chars, max {maxSize}, overlap {overlap}";

Chunk("abc");                       // defaults used
Chunk("abc", 500);                  // overlap still 100
Chunk("abc", overlap: 50);          // named argument skips maxSize
```

Named arguments also make long calls readable:
`new RetrievedSource(Label: "S1", ChunkId: id, Score: 0.8, …)`.

## Overloading

Several methods can share a name if their parameter lists differ:

```csharp
static double Average(int a, int b) => (a + b) / 2.0;
static double Average(double[] values) => values.Sum() / values.Length;
```

## `out` parameters

A way to return a second value. You've seen it with `TryParse`:

```csharp
if (int.TryParse("42", out int number))
    Console.WriteLine(number * 2);

var counts = new Dictionary<string, int>();
counts.TryGetValue("pdf", out var used);   // used = 0 if missing
```

## Local functions

A method declared inside another method, visible only there:

```csharp
void Process(List<string> lines)
{
    var buffer = new List<string>();

    void Flush()                // can use `buffer` from the outer method
    {
        if (buffer.Count == 0) return;
        Console.WriteLine(string.Join(" ", buffer));
        buffer.Clear();
    }

    foreach (var line in lines)
    {
        if (line.StartsWith("#")) { Flush(); continue; }
        buffer.Add(line);
    }
    Flush();
}
```

StudyApp's chunker is built around exactly this kind of local `Flush()`.

:::tip[Where StudyApp uses this]
[The chunker, line by line](/doc/studyapp/latest/indexing/chunker/) has a local `Flush()` function,
expression-bodied helpers and named arguments.
:::

## Exercises

1. Write `static bool IsRelevant(double score, double minScore = 0.55)` and call it with and
   without the second argument.
2. Write `static string Breadcrumb(string[] headings)` that joins the **last three** headings
   with `" > "`.
3. Write `static (int Words, int Chars) Count(string text)` that returns both counts. (A sneak
   peek at tuples: return `(words, chars);`.)

<details>
<summary>Solutions</summary>

```csharp
static bool IsRelevant(double score, double minScore = 0.55) => score >= minScore;
Console.WriteLine(IsRelevant(0.6));        // True
Console.WriteLine(IsRelevant(0.6, 0.7));   // False

static string Breadcrumb(string[] headings)
{
    int start = Math.Max(0, headings.Length - 3);
    var last = new string[headings.Length - start];
    Array.Copy(headings, start, last, 0, last.Length);
    return string.Join(" > ", last);
}
// with LINQ (chapter 4): string.Join(" > ", headings.TakeLast(3));

static (int Words, int Chars) Count(string text) =>
    (text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length, text.Length);
var c = Count("pods talk to services");
Console.WriteLine($"{c.Words} words, {c.Chars} chars");
```

</details>
