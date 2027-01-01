---
title: "using, IDisposable & files"
description: "Releasing resources deterministically with using and await using, the IDisposable pattern, and reading and writing files and streams safely."
sidebar:
  order: 2
---

## Why disposal exists

The garbage collector frees **memory**, but some objects hold **other** resources: open files,
network connections, database transactions. Those should be released as soon as you're done,
not "eventually". Such types implement `IDisposable` (a `Dispose()` method) or
`IAsyncDisposable` (`DisposeAsync()`).

## `using`

```csharp
using (var writer = new StreamWriter("notes.txt"))
{
    writer.WriteLine("Week 3");
}   // writer.Dispose() runs here, even if an exception was thrown

// modern form: disposed at the end of the enclosing block/method
using var reader = new StreamReader("notes.txt");
Console.WriteLine(reader.ReadToEnd());
```

`using` is shorthand for `try { … } finally { x.Dispose(); }`.

For async resources:

```csharp
await using var stream = File.OpenRead("report.pdf");
await using var transaction = await db.Database.BeginTransactionAsync();
```

## Files: the easy way

```csharp
File.WriteAllText("hello.txt", "Hello!");
string text = File.ReadAllText("hello.txt");
byte[] bytes = await File.ReadAllBytesAsync("diagram.png");
bool exists = File.Exists("hello.txt");
File.Delete("hello.txt");

Directory.CreateDirectory("files/documents");
string path = Path.Combine("files", "documents", "report.pdf");   // OS-correct separators
string ext = Path.GetExtension(path);                              // ".pdf"
string name = Path.GetFileName(path);                              // "report.pdf"
```

## Streams

A **stream** is a sequence of bytes you read or write piece by piece, so it doesn't need to fit
in memory:

```csharp
await using var input = File.OpenRead("big.pdf");
await using var output = File.Create("copy.pdf");
await input.CopyToAsync(output);
```

Uploads in ASP.NET Core arrive as streams (`file.OpenReadStream()`), and downloads are returned
as streams.

:::caution[Common mistake: using a disposed object]
```csharp
Stream GetStream() { using var s = File.OpenRead("a.txt"); return s; }   // 💥 returned already disposed
```
Don't dispose something you hand to a caller. The **receiver** owns it and disposes it.
:::

:::tip[Where StudyApp uses this]
[File storage](/doc/studyapp/latest/data/file-storage/) saves uploads with `File.Create` +
`CopyToAsync`. The [atomic chunk replace](/doc/studyapp/latest/indexing/vector-storage-and-reindex/)
uses `await using var transaction`. The [worker](/doc/studyapp/latest/indexing/worker/) creates
a DI scope per event with `using var scope`.
:::

## Exercises

1. Write three lines to `todo.txt`, then read and print them with line numbers.
2. Copy a file using streams, then print both files' sizes (`new FileInfo(path).Length`).
3. Use `Path.Combine` to build `files/images/document/abc.png` and print its directory and extension.

<details>
<summary>Solutions</summary>

```csharp
// 1
File.WriteAllLines("todo.txt", ["read chapter 4", "do exercises", "rest"]);
var lines = File.ReadAllLines("todo.txt");
for (int i = 0; i < lines.Length; i++) Console.WriteLine($"{i + 1}. {lines[i]}");

// 2
await using (var src = File.OpenRead("todo.txt"))
await using (var dst = File.Create("todo-copy.txt"))
    await src.CopyToAsync(dst);
Console.WriteLine($"{new FileInfo("todo.txt").Length} / {new FileInfo("todo-copy.txt").Length}");

// 3
var p = Path.Combine("files", "images", "document", "abc.png");
Console.WriteLine(Path.GetDirectoryName(p));
Console.WriteLine(Path.GetExtension(p));
```

</details>
