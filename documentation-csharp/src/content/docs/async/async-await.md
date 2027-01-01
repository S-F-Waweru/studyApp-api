---
title: "async & await"
description: "Why asynchronous code exists, Task and Task<T>, async/await step by step, running work concurrently with Task.WhenAll, and the rules that keep async code correct."
sidebar:
  order: 1
---

## The problem: waiting

Calling a database, a file or an AI model means **waiting**: milliseconds to minutes. If a thread
just sits there blocked, a web server quickly runs out of threads. **Asynchronous** code lets the
thread do other work while waiting, then resume when the result arrives.

## `Task` and `Task<T>`

A `Task` represents work that will finish later. `Task<T>` will produce a `T`.

```csharp
Task<string> pageTask = httpClient.GetStringAsync("https://example.com");   // started, not finished
string page = await pageTask;                                               // wait without blocking
```

## `async` / `await`

```csharp
static async Task<int> CountWordsAsync(string path)
{
    string text = await File.ReadAllTextAsync(path);   // 1. start reading, give the thread back
                                                       // 2. ...resume here when the file is read
    return text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
}

int words = await CountWordsAsync("notes.txt");
Console.WriteLine(words);
```

- `async` on a method allows `await` inside it.
- `await task` **pauses this method** (not the thread) until the task completes, then continues
  with its result.
- An `async` method returns `Task` (no value), `Task<T>` (a value), or rarely `ValueTask<T>`.
- By convention its name ends in **`Async`**.

```mermaid
sequenceDiagram
    participant M as Your method
    participant T as Thread
    participant D as Disk / network / AI model
    M->>D: ReadAllTextAsync (start)
    M-->>T: await → thread is free for other requests
    D-->>M: data ready
    T->>M: resume after await
```

Top-level statements can use `await` directly. That's why StudyApp's `Program.cs` can
`await ...MigrateAsync()`.

## Running things at the same time

```csharp
// sequential: total ≈ a + b
var notes = await LoadNotesAsync();
var docs = await LoadDocumentsAsync();

// concurrent: total ≈ max(a, b)
var notesTask = LoadNotesAsync();
var docsTask = LoadDocumentsAsync();
await Task.WhenAll(notesTask, docsTask);
var (n, d) = (notesTask.Result, docsTask.Result);   // .Result is safe here: both are complete
```

:::caution[EF Core: one operation at a time]
A single `DbContext` doesn't support two queries running concurrently. Don't `Task.WhenAll` two
queries on the same context. That's one reason StudyApp's code awaits database calls one by one.
:::

## The rules

1. **Async all the way.** If you call an async method, `await` it, and make your method `async`
   too.
2. **Never block on async code** with `.Result`, `.Wait()` or `.GetAwaiter().GetResult()` on an
   unfinished task. It wastes a thread and can deadlock.
3. **Don't use `async void`** (except event handlers). Exceptions in it can't be caught by the
   caller. Return `Task`.
4. **Exceptions flow through `await`**: wrap the `await` in `try/catch` as usual.

```csharp
try
{
    var reply = await llm.GenerateReplyAsync(prompt);
}
catch (HttpRequestException ex)
{
    Console.WriteLine($"Model unreachable: {ex.Message}");
}
```

:::tip[Where StudyApp uses this]
Almost every method in StudyApp is async: repositories (`await _context.SaveChangesAsync()`),
providers (`await client.SendAsync(request)`), the [chat service](/doc/studyapp/latest/chat/chat-service/).
The docs flag the one [sync-over-async exception](/doc/studyapp/latest/architecture/csharp-patterns/#async--await).
:::

## Exercises

1. Write `async Task<string> SlowHelloAsync(string name)` that waits 1 second (`await Task.Delay(1000)`)
   and returns a greeting. Call it and print the result.
2. Call `SlowHelloAsync` three times **sequentially** and then **concurrently** with `Task.WhenAll`,
   timing both with `System.Diagnostics.Stopwatch`.
3. Make one call throw (`if (name == "x") throw new InvalidOperationException("bad")`) and catch it
   around the `await`.

<details>
<summary>Solutions</summary>

```csharp
using System.Diagnostics;

static async Task<string> SlowHelloAsync(string name)
{
    await Task.Delay(1000);
    if (name == "x") throw new InvalidOperationException("bad");
    return $"Hello, {name}";
}

Console.WriteLine(await SlowHelloAsync("Amina"));

var sw = Stopwatch.StartNew();
foreach (var n in new[] { "a", "b", "c" }) await SlowHelloAsync(n);
Console.WriteLine($"sequential: {sw.ElapsedMilliseconds} ms");   // ~3000

sw.Restart();
var results = await Task.WhenAll(new[] { "a", "b", "c" }.Select(SlowHelloAsync));
Console.WriteLine($"concurrent: {sw.ElapsedMilliseconds} ms");   // ~1000

try { await SlowHelloAsync("x"); }
catch (InvalidOperationException ex) { Console.WriteLine($"caught: {ex.Message}"); }
```

</details>
