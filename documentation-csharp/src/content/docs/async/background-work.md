---
title: "Background work: channels & async streams"
description: "Producer/consumer queues with System.Threading.Channels, await foreach over IAsyncEnumerable, and why background indexing is built this way."
sidebar:
  order: 3
---

## The pattern: hand work to someone else

Some work (embedding a 300-page PDF) is too slow to do while a user waits. The solution is a
**queue**: the request *enqueues* a job and returns immediately, and a **background consumer**
processes jobs one by one.

```mermaid
flowchart LR
    R1["request 1"] -- "WriteAsync" --> Q[["Channel&lt;Job&gt;"]]
    R2["request 2"] -- "WriteAsync" --> Q
    Q -- "ReadAllAsync" --> W["background worker"]
```

## `Channel<T>`: an async queue in memory

```csharp
using System.Threading.Channels;

var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(100)
{
    FullMode = BoundedChannelFullMode.Wait,   // writers wait when full (or DropOldest, DropNewest)
    SingleReader = true
});

// consumer
var worker = Task.Run(async () =>
{
    await foreach (var job in channel.Reader.ReadAllAsync())   // waits for items, no busy loop
    {
        Console.WriteLine($"processing {job}");
        await Task.Delay(500);
    }
    Console.WriteLine("queue closed, worker done");
});

// producers
for (int i = 1; i <= 5; i++)
{
    await channel.Writer.WriteAsync($"doc-{i}");
    Console.WriteLine($"queued doc-{i}");     // returns immediately
}

channel.Writer.Complete();   // no more items
await worker;
```

All five "queued" lines print almost instantly, then the worker processes them at its own pace.

## `await foreach` and `IAsyncEnumerable<T>`

`ReadAllAsync()` returns an **async stream**: a sequence whose items arrive over time. You can
write your own with `async` + `yield return`:

```csharp
static async IAsyncEnumerable<int> TicksAsync(int count)
{
    for (int i = 0; i < count; i++)
    {
        await Task.Delay(200);
        yield return i;
    }
}

await foreach (var t in TicksAsync(3)) Console.WriteLine(t);
```

## In a real app

In ASP.NET Core the consumer is a **`BackgroundService`**: a class the host starts at startup and
stops at shutdown (chapter 8). The channel is registered once (a singleton) and injected into both
the request handlers and the worker.

:::caution[In-memory means volatile]
A `Channel<T>` lives in process memory. If the app restarts, queued jobs are lost. Durable queues
(RabbitMQ, Azure Service Bus, a database "outbox" table) survive restarts, at the cost of extra
infrastructure.
:::

:::tip[Where StudyApp uses this]
This is exactly StudyApp's indexing design: [Domain events & the channel](/doc/studyapp/latest/indexing/events-and-channels/)
and [the worker](/doc/studyapp/latest/indexing/worker/). Saving a note writes the row, enqueues a
`NoteUpdated` event and returns, and the worker embeds it in the background.
:::

## Exercises

1. Run the channel example. Change `FullMode` to `DropOldest`, capacity to `2`, and enqueue 10
   items quickly. Which ones get processed?
2. Add a second consumer task reading the same channel (set `SingleReader = false`). How is the
   work shared?
3. Write an `IAsyncEnumerable<string>` that yields the lines of a file one at a time
   (`File.ReadLinesAsync` exists in .NET 7+, or use a `StreamReader`).

<details>
<summary>Solutions</summary>

1. Only the last couple of items (plus any the worker had already picked up). Older ones were
   dropped to make room. That's fine for "re-index this note" events (newer ones supersede older
   ones), and dangerous for "delete" events.
2. Each item goes to **one** of the consumers, whichever reads first. That's the
   competing-consumers pattern.

```csharp
// 3
static async IAsyncEnumerable<string> LinesAsync(string path)
{
    using var reader = new StreamReader(path);
    while (await reader.ReadLineAsync() is { } line)
        yield return line;
}
await foreach (var line in LinesAsync("todo.txt")) Console.WriteLine(line);
```

</details>
