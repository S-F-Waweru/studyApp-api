---
title: "Middleware, the pipeline & hosted services"
description: "How a request flows through middleware, why order matters (CORS, authentication, authorization), writing custom middleware, and BackgroundService for work that runs for the app's lifetime."
sidebar:
  order: 3
---

## The request pipeline

Every request passes through a chain of **middleware** before reaching your endpoint, and the
response passes back out through the same chain:

```mermaid
flowchart LR
    Req["request"] --> M1["ForwardedHeaders"] --> M2["CORS"] --> M3["Authentication"] --> M4["Authorization"] --> M5["Rate limiter"] --> E["your endpoint"]
    E --> Resp["response (back out through the chain)"]
```

```csharp
var app = builder.Build();

app.UseCors("AllowAngular");      // added in this order...
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();             // ...endpoints at the end
app.Run();
```

**Order matters.** Authorization must come after authentication (it needs to know *who* you
are), and CORS must come before both (browser "preflight" requests carry no token).

## Writing middleware

```csharp
app.Use(async (context, next) =>
{
    var started = DateTime.UtcNow;
    await next(context);                         // call the rest of the pipeline
    var ms = (DateTime.UtcNow - started).TotalMilliseconds;
    Console.WriteLine($"{context.Request.Method} {context.Request.Path} → {context.Response.StatusCode} in {ms:F0} ms");
});
```

Code **before** `next` runs on the way in, and code **after** runs on the way out. A middleware
can also short-circuit by writing a response and *not* calling `next` (that's how a 401 or 429
happens).

## Hosted services: work that runs in the background

```csharp
public class Heartbeat(ILogger<Heartbeat> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("still alive at {Time}", DateTime.UtcNow);
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }
}

builder.Services.AddHostedService<Heartbeat>();
```

- The host calls `ExecuteAsync` once at startup, and signals `stoppingToken` at shutdown.
- Hosted services are **singletons**. To use a `DbContext`, create a scope per unit of work (see
  [Dependency injection](../../dotnet/dependency-injection/)).
- Combine with a `Channel<T>` ([Background work](../../async/background-work/)) for a job queue.

## Environments

`ASPNETCORE_ENVIRONMENT` (`Development`, `Staging`, `Production`) changes behaviour:

```csharp
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();                // API docs only in dev
}
```

:::tip[Where StudyApp uses this]
[Program.cs, line by line §20](/doc/studyapp/latest/architecture/program-cs/#20-the-middleware-pipeline)
explains StudyApp's pipeline order. [The worker](/doc/studyapp/latest/indexing/worker/) is a
`BackgroundService` reading a channel.
:::

## Exercises

1. Add the timing middleware above to your notes API and watch the console.
2. Add middleware that returns `503` with the text `"maintenance"` for every request when an env
   var `MAINTENANCE=1` is set, without calling `next`.
3. Write a `BackgroundService` that every 5 seconds logs how many notes exist (inject the singleton
   `NoteStore`).

<details>
<summary>Solutions</summary>

```csharp
// 2
app.Use(async (context, next) =>
{
    if (Environment.GetEnvironmentVariable("MAINTENANCE") == "1")
    {
        context.Response.StatusCode = 503;
        await context.Response.WriteAsync("maintenance");
        return;                                // short-circuit
    }
    await next(context);
});

// 3
public class NoteCounter(NoteStore store, ILogger<NoteCounter> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            logger.LogInformation("{Count} notes", store.Notes.Count);
            await Task.Delay(5000, ct);
        }
    }
}
// builder.Services.AddHostedService<NoteCounter>();
```

</details>
