---
title: "Decisions & loops"
description: "if/else, switch statements, for, foreach, while, break and continue — with arrays as the first collection."
sidebar:
  order: 3
---

## `if` / `else if` / `else`

```csharp
double score = 0.62;

if (score >= 0.8)
{
    Console.WriteLine("strong match");
}
else if (score >= 0.55)
{
    Console.WriteLine("relevant");
}
else
{
    Console.WriteLine("ignore");
}
```

Braces are optional for a single statement (`if (x) return;`). StudyApp does this often for
early exits.

## `switch`

```csharp
string extension = ".pdf";

switch (extension)
{
    case ".pdf":
        Console.WriteLine("PDF reader");
        break;
    case ".docx":
    case ".pptx":
        Console.WriteLine("Office reader");
        break;
    default:
        Console.WriteLine("Unsupported");
        break;
}
```

Each `case` must end with `break` (or `return`). Chapter 3 shows the shorter **switch
expression** that StudyApp prefers.

## Arrays

```csharp
string[] fruits = { "mango", "banana", "pawpaw" };
int[] scores = new int[3];    // [0, 0, 0]

Console.WriteLine(fruits[0]);       // mango (indexes start at 0)
Console.WriteLine(fruits.Length);   // 3
scores[1] = 90;
```

An array has a **fixed** length. For growing lists, use `List<T>` (chapter 4).

:::caution[Common mistake: off by one]
The last element is `fruits[fruits.Length - 1]`. `fruits[fruits.Length]` throws
`IndexOutOfRangeException`.
:::

## Loops

```csharp
// for: when you need the index
for (int i = 0; i < fruits.Length; i++)
    Console.WriteLine($"{i}: {fruits[i]}");

// foreach: the everyday loop over any collection
foreach (var fruit in fruits)
    Console.WriteLine(fruit);

// while: repeat while a condition holds
int attempts = 0;
while (attempts < 5)
{
    attempts++;
}

// do-while: runs at least once
do { attempts--; } while (attempts > 0);
```

### `break` and `continue`

```csharp
foreach (var chunk in chunks)
{
    if (selected.Count >= 8) break;        // stop the whole loop
    if (chunk.Score < 0.55) continue;      // skip to the next item
    selected.Add(chunk);
}
```

That's almost exactly the shape of StudyApp's diversity loop in the retrieval service.

:::tip[Where StudyApp uses this]
[The retrieval service](/doc/studyapp/latest/retrieval/retrieval-service/#step-3-diversity-caps)
loops over candidates with `break` and `continue` to pick the best passages for the AI.
:::

## Exercises

1. Print the numbers 1–20, but print `Fizz` for multiples of 3, `Buzz` for multiples of 5, and
   `FizzBuzz` for both.
2. Given `double[] scores = { 0.81, 0.42, 0.66, 0.55, 0.31 }`, count how many are ≥ 0.55.
3. Given the same array, print the first score below 0.5 and stop.

<details>
<summary>Solutions</summary>

```csharp
// 1
for (int i = 1; i <= 20; i++)
{
    if (i % 15 == 0) Console.WriteLine("FizzBuzz");
    else if (i % 3 == 0) Console.WriteLine("Fizz");
    else if (i % 5 == 0) Console.WriteLine("Buzz");
    else Console.WriteLine(i);
}

// 2
double[] scores = { 0.81, 0.42, 0.66, 0.55, 0.31 };
int relevant = 0;
foreach (var s in scores)
    if (s >= 0.55) relevant++;
Console.WriteLine(relevant);   // 3

// 3
foreach (var s in scores)
{
    if (s < 0.5) { Console.WriteLine(s); break; }   // 0.42
}
```

</details>
