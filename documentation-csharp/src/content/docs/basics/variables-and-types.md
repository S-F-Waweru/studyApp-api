---
title: "Variables & types"
description: "Declaring variables, the built-in types (int, double, decimal, bool, char, string, DateTime, Guid), var, constants, and converting between types."
sidebar:
  order: 1
---

## A variable is a named box with a type

```csharp
int age = 21;
string name = "Amina";
double height = 1.68;
bool isIntern = true;

Console.WriteLine($"{name} is {age}");
```

C# is **statically typed**: every variable has a type fixed at compile time. You can't put a
string into an `int` box. The compiler stops you:

```csharp
int age = "21";   // error CS0029: Cannot implicitly convert type 'string' to 'int'
```

## The types you'll use most

| Type | Holds | Example |
|---|---|---|
| `int` | Whole numbers (±2.1 billion) | `int pages = 280;` |
| `long` | Big whole numbers | `long bytes = 5_000_000_000;` |
| `double` | Decimal numbers (fast, approximate) | `double score = 0.55;` |
| `float` | Smaller, less precise decimals | `float x = 0.5f;` (AI embeddings are `float[]`) |
| `decimal` | Exact decimals, for money | `decimal price = 19.99m;` |
| `bool` | `true` / `false` | `bool done = false;` |
| `char` | One character | `char grade = 'A';` |
| `string` | Text | `string title = "Week 3";` |
| `DateTime` | Date + time | `DateTime now = DateTime.UtcNow;` |
| `Guid` | 128-bit unique id | `Guid id = Guid.NewGuid();` |

`_` in numbers is just for readability. The suffixes `f` (float) and `m` (decimal) tell the
compiler which type a literal is.

:::note[Terminology]
A **literal** is a value written directly in code: `21`, `"Amina"`, `true`, `0.55`.
:::

## `var`: let the compiler infer the type

```csharp
var count = 10;            // int
var title = "Notes";       // string
var id = Guid.NewGuid();   // Guid
```

`var` is **still statically typed**. The type is just inferred from the right-hand side. You
can't later assign a different type to `count`. StudyApp uses `var` almost everywhere
for local variables.

## Constants

```csharp
const int MaxPerSource = 3;
const string Admin = "Admin";
```

A `const` can never change and must be known at compile time. StudyApp has
`private const int HistoryLimit = 12;` in its chat service.

## Converting between types

```csharp
int whole = 7;
double asDouble = whole;          // implicit: always safe (int fits in double)
int back = (int)3.99;             // explicit cast: truncates → 3

int parsed = int.Parse("42");             // string → int; throws if invalid
bool ok = int.TryParse("abc", out var n); // safe: ok = false, n = 0
string text = 42.ToString();              // anything → string
Guid g = Guid.Parse("3f1c2b8e-0000-4000-8000-000000000001");
```

:::caution[Common mistake: integer division]
```csharp
Console.WriteLine(7 / 2);     // 3   (int / int = int)
Console.WriteLine(7 / 2.0);   // 3.5
Console.WriteLine(7.0 / 4);   // 1.75
```
StudyApp estimates tokens with `text.Length / 4`, an *intentional* integer division.
:::

## Default values

Uninitialised fields get default values: `0` for numbers, `false` for `bool`, `null` for
`string` and other reference types, `Guid.Empty` (all zeros) for `Guid`. `default` gives
you the default of any type: `int x = default; // 0`.

:::tip[Where StudyApp uses this]
Entities are built from exactly these types. See `VectorChunk` in
[the domain model](/doc/studyapp/latest/architecture/domain-model/): `Guid Id`, `string ChunkText`,
`int TokenCount`, `DateTime CreatedAt`, and an embedding made of `float`s.
:::

## Exercises

1. Declare variables for a book: title, page count, price (exact) and whether you've finished
   it. Print a sentence using all four.
2. Read two numbers as strings (`"17"`, `"5"`), convert them, and print their sum, their
   integer division and their real division.
3. Use `int.TryParse` on `"12a"` and print a friendly message when it fails.

<details>
<summary>Solutions</summary>

```csharp
// 1
string title = "Clean Code";
int pages = 464;
decimal price = 39.99m;
bool finished = false;
Console.WriteLine($"{title}: {pages} pages, {price} KES, finished: {finished}");

// 2
int a = int.Parse("17"), b = int.Parse("5");
Console.WriteLine(a + b);            // 22
Console.WriteLine(a / b);            // 3
Console.WriteLine((double)a / b);    // 3.4

// 3
if (int.TryParse("12a", out var value))
    Console.WriteLine($"Parsed {value}");
else
    Console.WriteLine("That isn't a whole number.");
```

</details>
