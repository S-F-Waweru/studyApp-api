---
title: "Lambdas & delegates"
description: "Functions as values: lambda syntax, Func and Action, closures, method groups, and where lambdas appear in ASP.NET Core and EF Core configuration."
sidebar:
  order: 2
---

## A function you can pass around

A **lambda** is an anonymous function, written `parameters => body`:

```csharp
Func<int, int> square = x => x * x;
Console.WriteLine(square(5));            // 25

Func<double, bool> isRelevant = score => score >= 0.55;
Action<string> log = message => Console.WriteLine($"[log] {message}");
log("indexing started");

Func<int, int, int> add = (a, b) => a + b;
Func<string> now = () => DateTime.Now.ToString("T");
```

| Type | Means |
|---|---|
| `Func<T1, …, TResult>` | takes inputs, **returns** `TResult` (the last type) |
| `Action<T1, …>` | takes inputs, returns nothing |
| `Predicate<T>` | `Func<T, bool>` with a name |

Multi-line bodies use braces and `return`:

```csharp
Func<string, string> clean = text =>
{
    var trimmed = text.Trim();
    return trimmed.Length == 0 ? "(empty)" : trimmed;
};
```

## Why it matters: passing behaviour

```csharp
static List<double> Filter(List<double> values, Func<double, bool> keep)
{
    var result = new List<double>();
    foreach (var v in values) if (keep(v)) result.Add(v);
    return result;
}

var scores = new List<double> { 0.81, 0.42, 0.66 };
Filter(scores, s => s >= 0.55);    // [0.81, 0.66]
Filter(scores, s => s < 0.5);      // [0.42]
```

That's exactly what LINQ's `Where` does (next lesson).

## Closures: lambdas remember variables

```csharp
double minScore = 0.55;
Func<double, bool> passes = s => s >= minScore;   // captures minScore
minScore = 0.7;
Console.WriteLine(passes(0.6));                    // False — it sees the current value
```

## Method groups

If a method already has the right shape, pass its name:

```csharp
static bool IsRelevant(double s) => s >= 0.55;
Filter(scores, IsRelevant);               // same as s => IsRelevant(s)
workspaces.Select(ToDto);                 // StudyApp style
```

## Lambdas in configuration code

ASP.NET Core and EF Core configure things with lambdas. Read them as "here's how to set it up":

```csharp
builder.Services.AddHttpClient("ai-chat", client => client.Timeout = TimeSpan.FromMinutes(5));

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAngular", policy => policy.WithOrigins("http://localhost:4200").AllowAnyHeader());
});

modelBuilder.Entity<Note>(entity =>
{
    entity.HasKey(n => n.Id);
    entity.Property(n => n.Title).HasMaxLength(300);
});
```

In `entity.Property(n => n.Title)`, the lambda isn't *run*: EF reads it to learn **which
property** you mean. That's an **expression tree**, and it's also how LINQ-to-database works
(chapter 9).

:::tip[Where StudyApp uses this]
[Program.cs, line by line](/doc/studyapp/latest/architecture/program-cs/) is full of configuration
lambdas. [AppDbContext](/doc/studyapp/latest/data/appdbcontext-and-ownership/) configures every
entity with them.
:::

## Exercises

1. Create a `Func<string, int>` that returns the estimated tokens of a text (`Length / 4`, at
   least 1) and apply it to three strings.
2. Write `static void Repeat(int times, Action<int> action)` and use it to print `Attempt 1`…`Attempt 3`.
3. Predict the output, then run it:
   ```csharp
   var actions = new List<Action>();
   for (int i = 0; i < 3; i++) actions.Add(() => Console.Write(i));
   foreach (var a in actions) a();
   ```

<details>
<summary>Solutions</summary>

```csharp
Func<string, int> tokens = t => Math.Max(1, t.Length / 4);
foreach (var t in new[] { "", "hello world", "Services select pods by label" })
    Console.WriteLine(tokens(t));   // 1, 2, 7

static void Repeat(int times, Action<int> action) { for (int i = 1; i <= times; i++) action(i); }
Repeat(3, n => Console.WriteLine($"Attempt {n}"));
```

3. Prints `333`. Every lambda captured the **same** variable `i`, which is 3 when they run. A
   `foreach` loop variable, by contrast, is fresh per iteration.

</details>
