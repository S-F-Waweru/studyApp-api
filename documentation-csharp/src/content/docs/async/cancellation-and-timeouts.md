---
title: "Cancellation & timeouts"
description: "CancellationToken and CancellationTokenSource, passing tokens down, timeouts, and the TaskCanceledException you get when an AI call takes too long."
sidebar:
  order: 2
---

## Why cancel?

A user closes the browser tab, the app shuts down, or an AI model takes 10 minutes. Work that
nobody needs any more should **stop**. .NET uses a cooperative signal for this: the
**`CancellationToken`**.

```csharp
using var cts = new CancellationTokenSource();
cts.CancelAfter(TimeSpan.FromSeconds(2));          // or cts.Cancel() at any time

try
{
    await Task.Delay(5000, cts.Token);              // honours the token
}
catch (OperationCanceledException)
{
    Console.WriteLine("Cancelled after 2 s");
}
```

- The **source** (`CancellationTokenSource`) decides *when* to cancel.
- The **token** is passed to work that should *listen*.

## Pass tokens down

The convention is a last parameter `CancellationToken ct = default`, passed to every async call
inside:

```csharp
public async Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
{
    using var response = await _client.PostAsJsonAsync("/api/embeddings", new { model, prompt = text }, ct);
    response.EnsureSuccessStatusCode();
    return (await response.Content.ReadFromJsonAsync<EmbeddingResponse>(ct))!.Embedding;
}
```

In your own loops, check it:

```csharp
foreach (var chunk in chunks)
{
    ct.ThrowIfCancellationRequested();
    await EmbedAsync(chunk, ct);
}
```

Where tokens come from in ASP.NET Core:

| Source | Cancelled when |
|---|---|
| An action parameter `CancellationToken ct` | The HTTP client disconnects |
| `BackgroundService.ExecuteAsync(CancellationToken stoppingToken)` | The app shuts down |
| Your own `CancellationTokenSource` | You decide |

## Timeouts

```csharp
var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
```

When an `HttpClient` timeout expires, the call throws **`TaskCanceledException`**, *not*
`HttpRequestException`. To tell "timed out" from "the caller cancelled":

```csharp
catch (TaskCanceledException) when (!ct.IsCancellationRequested)
{
    // our token wasn't cancelled → it was the HttpClient timeout
    reply = "(The model took too long to answer.)";
}
```

:::tip[Where StudyApp uses this]
StudyApp gives its AI HTTP clients 5-minute (chat) and 2-minute (embedding) timeouts. Its docs
point out that a chat timeout isn't caught and becomes a 500. See
[Ollama providers](/doc/studyapp/latest/ai-providers/ollama/#translating-errors) and
[the worker loop](/doc/studyapp/latest/indexing/worker/#the-loop), which stops on `stoppingToken`.
:::

## Exercises

1. Start `Task.Delay(10_000, token)` and cancel it after 1 second from a `CancellationTokenSource`.
2. Write `async Task CountAsync(int to, CancellationToken ct)` that prints 1…`to` with a 300 ms
   delay between numbers and stops cleanly when cancelled.
3. Use `HttpClient { Timeout = TimeSpan.FromMilliseconds(1) }` to fetch any URL and catch the
   timeout separately from other errors.

<details>
<summary>Solutions</summary>

```csharp
// 1
using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
try { await Task.Delay(10_000, cts.Token); }
catch (OperationCanceledException) { Console.WriteLine("cancelled"); }

// 2
static async Task CountAsync(int to, CancellationToken ct)
{
    try
    {
        for (int i = 1; i <= to; i++) { Console.WriteLine(i); await Task.Delay(300, ct); }
    }
    catch (OperationCanceledException) { Console.WriteLine("stopped"); }
}
using var cts2 = new CancellationTokenSource(1000);
await CountAsync(100, cts2.Token);     // prints ~4 numbers, then "stopped"

// 3
var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(1) };
try { await http.GetStringAsync("https://example.com"); }
catch (TaskCanceledException) { Console.WriteLine("timed out"); }
catch (HttpRequestException ex) { Console.WriteLine($"network error: {ex.Message}"); }
```

</details>
