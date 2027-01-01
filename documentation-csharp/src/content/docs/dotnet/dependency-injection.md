---
title: "Dependency injection"
description: "Why classes receive their dependencies instead of creating them, the .NET service container, AddSingleton/AddScoped/AddTransient lifetimes, multiple implementations, and the scope-per-job pattern."
sidebar:
  order: 2
---

## The idea

Without DI, a class builds what it needs itself:

```csharp
public class NoteService
{
    private readonly NoteRepository _repository = new NoteRepository(new AppDbContext("Host=…"));
}
```

Now `NoteService` is welded to one database, one connection string, one repository. You can't
test it with fake data or swap the database.

With **dependency injection**, the class **asks** for what it needs in its constructor, as an
interface, and something else provides it:

```csharp
public class NoteService
{
    private readonly INoteRepository _repository;
    public NoteService(INoteRepository repository) => _repository = repository;
}
```

## The service container

.NET has a built-in **container**: you register "when someone asks for X, give them Y", and it
builds objects (and their dependencies, recursively) for you.

```csharp
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddSingleton<IClock, SystemClock>();
services.AddScoped<INoteRepository, InMemoryNoteRepository>();
services.AddScoped<NoteService>();

var provider = services.BuildServiceProvider();
using var scope = provider.CreateScope();
var noteService = scope.ServiceProvider.GetRequiredService<NoteService>();   // built with its repository
```

(Needs `dotnet add package Microsoft.Extensions.DependencyInjection` in a console app. ASP.NET
Core includes it.) In ASP.NET Core you just write `builder.Services.AddScoped<...>()` and the
framework resolves controllers for you.

## Lifetimes

| Lifetime | One instance per… | Use for |
|---|---|---|
| `AddSingleton` | whole application | Stateless helpers, caches, configuration objects, queues |
| `AddScoped` | **scope**: in a web app, one HTTP request | Database contexts, repositories, services that use them |
| `AddTransient` | every time it's requested | Lightweight, stateless objects |

```mermaid
flowchart LR
    subgraph App["Application lifetime"]
        S["Singleton: Channel, providers, options"]
        subgraph R1["Request 1 scope"]
            D1["DbContext #1"] --> Rp1["NoteRepository #1"]
        end
        subgraph R2["Request 2 scope"]
            D2["DbContext #2"] --> Rp2["NoteRepository #2"]
        end
    end
```

:::caution[The captive dependency]
A **singleton must not depend on a scoped service**: the scoped object would be captured and
live forever, shared across requests (a `DbContext` used concurrently breaks). ASP.NET Core
detects this in Development and throws at startup. A singleton that needs scoped services injects
`IServiceScopeFactory` and creates a scope per unit of work:

```csharp
public class Worker(IServiceScopeFactory scopes)
{
    public async Task ProcessAsync(Guid id)
    {
        using var scope = scopes.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<INoteRepository>();
        // ...
    }
}
```

This is exactly how StudyApp's background worker processes each indexing event.
:::

## Multiple implementations of one interface

```csharp
services.AddSingleton<IChatProvider, OllamaChatProvider>();
services.AddSingleton<IChatProvider, OpenAiCompatibleChatProvider>();

public class ConfiguredChatService(IEnumerable<IChatProvider> providers)
{
    public IChatProvider Pick(string type) => providers.First(p => p.Type == type);
}
```

Asking for `IEnumerable<IChatProvider>` gives you **all** registrations. Picking one at runtime
is how StudyApp switches AI vendors from a settings screen.

## Why it's worth it

- **Swappable:** change one registration line to use a different implementation.
- **Testable:** pass a fake repository in tests.
- **Explicit:** a constructor lists everything a class depends on.

:::tip[Where StudyApp uses this]
Every registration is explained in [Program.cs, line by line](/doc/studyapp/latest/architecture/program-cs/).
Lifetimes and the scope-per-event pattern are covered in
[C# & .NET patterns](/doc/studyapp/latest/architecture/csharp-patterns/#dependency-injection-and-lifetimes)
and [the worker](/doc/studyapp/latest/indexing/worker/#processasync-part-1-a-scope-per-event).
:::

## Exercises

1. Create `interface IGreeter`, two implementations, register **one** in a `ServiceCollection`,
   resolve it and call it. Swap the registration and run again.
2. Register a class `Counter` (with an `int Value` it increments) as **singleton**, resolve it
   twice and increment both. Repeat with **transient**. Explain the results.
3. Register both greeters and resolve `IEnumerable<IGreeter>`. Print how many you got.

<details>
<summary>Solutions</summary>

```csharp
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddSingleton<IGreeter, EnglishGreeter>();
services.AddSingleton<IGreeter, SwahiliGreeter>();
services.AddSingleton<Counter>();
var sp = services.BuildServiceProvider();

Console.WriteLine(sp.GetRequiredService<IGreeter>().Greet("Amina"));   // the LAST registration wins: Habari
Console.WriteLine(sp.GetServices<IGreeter>().Count());                 // 2

var c1 = sp.GetRequiredService<Counter>(); c1.Value++;
var c2 = sp.GetRequiredService<Counter>(); c2.Value++;
Console.WriteLine(c2.Value);   // singleton: 2 (same object). With AddTransient: 1 (new object each time)

interface IGreeter { string Greet(string n); }
class EnglishGreeter : IGreeter { public string Greet(string n) => $"Hello, {n}"; }
class SwahiliGreeter : IGreeter { public string Greet(string n) => $"Habari, {n}"; }
class Counter { public int Value { get; set; } }
```

</details>
