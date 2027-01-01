---
title: "Exceptions"
description: "try/catch/finally, throwing, exception types, filters with when, custom exceptions, throw expressions, and when to return a result instead of throwing."
sidebar:
  order: 1
---

## When something goes wrong

An **exception** is an object describing an error. When one is **thrown**, normal execution
stops and the runtime looks up the call stack for a matching `catch`:

```csharp
try
{
    int pages = int.Parse("abc");          // throws FormatException
    Console.WriteLine(pages);              // never runs
}
catch (FormatException ex)
{
    Console.WriteLine($"Not a number: {ex.Message}");
}
finally
{
    Console.WriteLine("always runs");      // runs whether or not an exception happened
}
```

If nothing catches it, the program crashes. In a web API, ASP.NET Core turns it into an HTTP
500 response.

## Common exception types

| Exception | Typical cause |
|---|---|
| `NullReferenceException` | Using a member of `null` |
| `ArgumentException` / `ArgumentNullException` | A method got an invalid argument |
| `InvalidOperationException` | The operation isn't valid in the current state |
| `FormatException` | Parsing failed |
| `KeyNotFoundException`, `IndexOutOfRangeException` | Missing key, bad index |
| `HttpRequestException` | An HTTP call failed (network, 4xx/5xx with `EnsureSuccessStatusCode`) |
| `TaskCanceledException` / `OperationCanceledException` | A timeout or cancellation (chapter 6) |
| `JsonException` | Invalid JSON |

## Throwing

```csharp
static void SetDimensions(int dims)
{
    if (dims != 768)
        throw new InvalidOperationException($"Only 768-dimensional models work, got {dims}.");
}
```

**Throw expressions** fit into an expression:

```csharp
var session = await sessions.GetByIdAsync(id)
    ?? throw new InvalidOperationException("Chat session not found");
```

## Catching specific exceptions, filters, re-throwing

```csharp
try
{
    reply = await llm.GenerateReplyAsync(prompt);
}
catch (InvalidOperationException ex)                               // only this type
{
    reply = $"(Assistant unavailable: {ex.Message})";
}
catch (TaskCanceledException) when (!ct.IsCancellationRequested)   // filter with `when`
{
    reply = "(Assistant timed out)";
}
```

- Catch the **most specific** type you can handle. Catching `Exception` everywhere hides bugs.
- `when (…)` adds a condition, and the catch applies only if it's true.
- `throw;` (no argument) inside a `catch` re-throws the same exception and **keeps the stack
  trace**. `throw ex;` resets it, so don't do that.

**Wrapping:** translate a low-level error into a meaningful one, keeping the original as
`InnerException`:

```csharp
catch (HttpRequestException ex)
{
    throw new InvalidOperationException($"Could not reach the model at {baseUrl}.", ex);
}
```

## Custom exceptions

```csharp
public class ResourceNotFoundException : Exception
{
    public ResourceNotFoundException(string message) : base(message) { }
}
```

A dedicated type lets one central place (an ASP.NET Core filter in StudyApp) turn it into an
HTTP 404.

## Exceptions vs. results

Exceptions are for **unexpected** problems. For **expected** outcomes (a wrong password, an
unsupported file), returning a value is clearer and faster:

```csharp
public record LoginResult(string? Token, string? Failure);

var result = Login(email, password);
if (result.Failure is not null) { /* show message */ }

// or the TryXxx pattern
if (!int.TryParse(input, out var n)) { /* handle */ }
```

StudyApp uses both: `ExtractionResult.Failed("Unsupported file type")` for expected failures, and
exceptions for broken dependencies.

:::tip[Where StudyApp uses this]
[The response envelope & error handling](/doc/studyapp/latest/api/envelope-and-errors/) maps
exception types to HTTP status codes. [The Ollama provider](/doc/studyapp/latest/ai-providers/ollama/#translating-errors)
wraps `HttpRequestException`. [ChatService](/doc/studyapp/latest/chat/chat-service/) turns model
failures into a visible message.
:::

## Exercises

1. Write `int SafeParse(string s)` that returns `-1` instead of throwing.
2. Write `double Divide(double a, double b)` that throws `ArgumentException` when `b == 0`, and call
   it inside `try/catch` to print the message.
3. Create `class EmbeddingDimensionException : Exception` and throw it when a vector's length
   isn't 768. Catch it specifically.

<details>
<summary>Solutions</summary>

```csharp
static int SafeParse(string s) => int.TryParse(s, out var n) ? n : -1;

static double Divide(double a, double b) =>
    b == 0 ? throw new ArgumentException("Cannot divide by zero", nameof(b)) : a / b;

try { Divide(1, 0); }
catch (ArgumentException ex) { Console.WriteLine(ex.Message); }

try
{
    float[] v = new float[1536];
    if (v.Length != 768) throw new EmbeddingDimensionException(v.Length);
}
catch (EmbeddingDimensionException ex) { Console.WriteLine(ex.Message); }

class EmbeddingDimensionException(int actual)
    : Exception($"Expected 768 dimensions, got {actual}.");
```

</details>
