---
title: "Value vs. reference types, structs & enums"
description: "Why copying an int differs from copying an object, structs vs classes, null, enums and how enums are stored and serialised."
sidebar:
  order: 2
---

## Two kinds of types

| | Value types | Reference types |
|---|---|---|
| Examples | `int`, `double`, `bool`, `DateTime`, `Guid`, `struct`s, `enum`s | `class`es, `string`, arrays, `List<T>`, records (by default) |
| A variable holds… | the value itself | a **reference** (address) to an object on the heap |
| Assigning copies… | the value | the reference: both variables point to the **same** object |
| Can be `null`? | No (unless `int?` etc.) | Yes |

```csharp
int a = 5;
int b = a;
b = 10;
Console.WriteLine(a);   // 5 — b got a copy

var n1 = new Note { Title = "A" };
var n2 = n1;            // same object!
n2.Title = "B";
Console.WriteLine(n1.Title);  // B
```

```mermaid
flowchart LR
    subgraph Stack["variables"]
        a["a = 5"]
        b["b = 10"]
        n1["n1 → •"]
        n2["n2 → •"]
    end
    subgraph Heap["objects"]
        obj["Note { Title = 'B' }"]
    end
    n1 --> obj
    n2 --> obj
```

`string` is a reference type that **behaves** like a value: it's immutable, and `==` compares the
text.

## Nullable value types

```csharp
int? pageCount = null;        // "maybe an int" — Nullable<int>
DateTime? indexedAt = null;

if (pageCount.HasValue) Console.WriteLine(pageCount.Value);
int pages = pageCount ?? 0;
```

StudyApp uses this for optional data: `int? PageCount`, `DateTime? IndexedAt`, `Guid? ParentFolderId`.

## Structs

```csharp
public struct Point
{
    public double X { get; set; }
    public double Y { get; set; }
}
```

A `struct` is a small **value type**. You'll rarely write one, but `DateTime`, `Guid` and
`TimeSpan` are structs.

## Enums: named constants

```csharp
public enum IndexStatus
{
    Pending = 0,
    Extracting = 1,
    Indexed = 2,
    Unchanged = 3,
    Skipped = 4,
    Failed = 5
}

var status = IndexStatus.Pending;
if (status == IndexStatus.Failed) { /* ... */ }

Console.WriteLine(status);                           // "Pending"
var parsed = Enum.Parse<IndexStatus>("Indexed");     // string → enum
bool ok = Enum.TryParse<IndexStatus>("indexed", ignoreCase: true, out var s2);
```

Enums give a fixed set of allowed values, so typos become compile errors. Underneath they're
integers. StudyApp stores them in the database **as strings** (readable, and safe if the order
changes) and sends them over HTTP as strings (`"indexStatus": "Indexed"`).

:::tip[Where StudyApp uses this]
`IndexStatus`, `ScopeType`, `ChatRole` and `AiProviderType` are all enums. See the enum table in
[the domain model](/doc/studyapp/latest/architecture/domain-model/#enums), and the
[status state diagram](/doc/studyapp/latest/indexing/overview/#index-statuses).
:::

## Exercises

1. Predict the output, then run it:
   ```csharp
   int[] x = { 1, 2, 3 };
   int[] y = x;
   y[0] = 99;
   Console.WriteLine(x[0]);
   ```
2. Define `enum ScopeType { Workspace, Folder }`. Parse `"folder"` (any case) and print it.
3. Write a method `string Describe(int? pages)` returning `"unknown length"` when `null`.

<details>
<summary>Solutions</summary>

1. `99`: arrays are reference types, so `x` and `y` point to the same array.

```csharp
// 2
if (Enum.TryParse<ScopeType>("folder", true, out var scope))
    Console.WriteLine(scope);   // Folder

// 3 — a local function, fine among top-level statements
static string Describe(int? pages) => pages is null ? "unknown length" : $"{pages} pages";
Console.WriteLine(Describe(null));

// type declarations must come after the top-level statements
enum ScopeType { Workspace, Folder }
```

</details>
