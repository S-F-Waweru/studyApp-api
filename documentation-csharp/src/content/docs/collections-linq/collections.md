---
title: "Collections"
description: "List<T>, Dictionary<TKey,TValue>, HashSet<T>, IEnumerable<T>, read-only interfaces, and iterators with yield return."
sidebar:
  order: 1
---

## `List<T>`: a growable array

```csharp
var titles = new List<string> { "Week 1", "Week 2" };
titles.Add("Week 3");
titles.Insert(0, "Intro");
titles.Remove("Week 2");
titles.Contains("Week 3");    // true
titles.Count;                 // 3
titles[0];                    // "Intro"
titles.Clear();
```

A list can be pre-sized when you know roughly how many items are coming:
`new List<VectorChunk>(specs.Count)`.

## `Dictionary<TKey, TValue>`: lookup by key

```csharp
var perSource = new Dictionary<Guid, int>();

perSource[sourceId] = 1;                         // add or overwrite
perSource.TryGetValue(sourceId, out var used);   // safe read: used = 0 if missing
if (perSource.ContainsKey(sourceId)) { /* ... */ }

foreach (var (key, value) in perSource)          // deconstruct KeyValuePair
    Console.WriteLine($"{key}: {value}");
```

:::caution[Common mistake]
`perSource[missingKey]` **throws** `KeyNotFoundException`. Use `TryGetValue` when the key may
be absent.
:::

## `HashSet<T>`: unique items, fast `Contains`

```csharp
var seen = new HashSet<string>();
seen.Add("abc");        // true  — added
seen.Add("abc");        // false — already there
```

StudyApp de-duplicates repeated PDF footers this way: `if (!seen.Add(spec.ContentHash)) continue;`.
Its scope resolver collects ids into `HashSet<Guid>`s so each folder is counted once.

## Interfaces: what a method promises

| Interface | Means | Typical use |
|---|---|---|
| `IEnumerable<T>` | "can be looped over" (`foreach`), possibly lazily | Parameters and LINQ results |
| `IReadOnlyList<T>` | indexable, has `Count`, can't be modified by the receiver | Returning lists you don't want callers to change |
| `ICollection<T>` / `IList<T>` | modifiable | Rarely in signatures |

```csharp
public record RetrievalResult(IReadOnlyList<VectorChunk> Chunks, IReadOnlyList<RetrievedSource> Sources);
```

Accept the **most general** type you need (`IEnumerable<T>`), and return something specific
enough to be useful (`IReadOnlyList<T>`).

## Iterators: `yield return`

A method returning `IEnumerable<T>` can produce items **one at a time**, on demand:

```csharp
static IEnumerable<string> SplitIntoChunks(string text, int size)
{
    for (int i = 0; i < text.Length; i += size)
        yield return text.Substring(i, Math.Min(size, text.Length - i));
}

foreach (var chunk in SplitIntoChunks("abcdefghij", 4))
    Console.WriteLine(chunk);   // abcd, efgh, ij
```

Nothing runs until someone loops. Each `yield return` hands one item over and pauses.
StudyApp's chunker splits long text into sentences with `yield return`.

:::tip[Where StudyApp uses this]
The [retrieval service](/doc/studyapp/latest/retrieval/retrieval-service/) uses a
`Dictionary<Guid,int>` for per-source caps, and the [chunker](/doc/studyapp/latest/indexing/chunker/)
uses `yield return`. The [scope resolver](/doc/studyapp/latest/retrieval/scope-resolver/)
builds `HashSet<Guid>`s.
:::

## Exercises

1. Count word frequencies in `"the pod and the service and the node"` with a
   `Dictionary<string,int>` and print each word with its count.
2. Given `string[] hashes = { "a1", "b2", "a1", "c3", "b2" }`, print each hash only the first time
   it appears, using a `HashSet`.
3. Write `IEnumerable<int> Evens(int max)` with `yield return`, and print the first 5.

<details>
<summary>Solutions</summary>

```csharp
// 1
var counts = new Dictionary<string, int>();
foreach (var w in "the pod and the service and the node".Split(' '))
{
    counts.TryGetValue(w, out var c);
    counts[w] = c + 1;
}
foreach (var (word, n) in counts) Console.WriteLine($"{word}: {n}");

// 2
var seen = new HashSet<string>();
foreach (var h in new[] { "a1", "b2", "a1", "c3", "b2" })
    if (seen.Add(h)) Console.WriteLine(h);   // a1, b2, c3

// 3
static IEnumerable<int> Evens(int max) { for (int i = 0; i <= max; i += 2) yield return i; }
foreach (var e in Evens(100))
{
    if (e > 8) break;
    Console.WriteLine(e);   // 0, 2, 4, 6, 8
}
```

</details>
