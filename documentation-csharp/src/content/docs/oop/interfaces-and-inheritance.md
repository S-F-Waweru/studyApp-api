---
title: "Interfaces, inheritance & polymorphism"
description: "Inheritance with base classes, virtual/override and abstract members, interfaces as contracts, and polymorphism — the foundation of StudyApp's swappable AI providers."
sidebar:
  order: 3
---

## Inheritance: "is a"

```csharp
public class Animal
{
    public string Name { get; set; } = "";
    public virtual string Speak() => "...";       // virtual: subclasses may override
}

public class Dog : Animal                          // Dog inherits from Animal
{
    public override string Speak() => "Woof";
}

Animal pet = new Dog { Name = "Rex" };
Console.WriteLine(pet.Speak());   // Woof — the Dog version runs
```

**Abstract** classes can't be instantiated and may force subclasses to implement members:

```csharp
public abstract class Shape
{
    public abstract double Area();                 // no body: subclasses must implement it
}
public class Circle : Shape
{
    public double R { get; init; }
    public override double Area() => Math.PI * R * R;
}
```

In real code you use inheritance mostly with **framework** classes:

```csharp
public class EventProcessingWorker : BackgroundService       // StudyApp: a long-running task
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) { /* ... */ }
}

public class NotesController : ControllerBase { /* ... */ }  // ASP.NET Core controllers
public class AppDbContext : DbContext { /* ... */ }          // EF Core database context
```

## Interfaces: "can do"

An **interface** is a contract: a list of members a type promises to have, with no implementation.

```csharp
public interface IEmbeddingProvider
{
    string Name { get; }
    Task<float[]> EmbedAsync(string text);
}

public class OllamaEmbeddingProvider : IEmbeddingProvider
{
    public string Name => "Ollama";
    public Task<float[]> EmbedAsync(string text) => /* call Ollama */ Task.FromResult(new float[768]);
}

public class OpenAiEmbeddingProvider : IEmbeddingProvider
{
    public string Name => "OpenAI";
    public Task<float[]> EmbedAsync(string text) => /* call OpenAI */ Task.FromResult(new float[768]);
}
```

By convention interface names start with `I`. A class can inherit **one** base class but
implement **many** interfaces: `class X : BaseClass, IFoo, IBar`.

## Polymorphism: code against the contract

```csharp
static async Task IndexAsync(IEmbeddingProvider provider, string text)
{
    var vector = await provider.EmbedAsync(text);    // works with ANY provider
    Console.WriteLine($"{provider.Name}: {vector.Length} dims");
}

await IndexAsync(new OllamaEmbeddingProvider(), "hello");
await IndexAsync(new OpenAiEmbeddingProvider(), "hello");
```

`IndexAsync` doesn't know or care which AI vendor it's talking to. **That's the single most
important design idea in StudyApp**: business logic depends on interfaces, and concrete classes
are plugged in at startup. Switching from Ollama to OpenAI is a configuration change, not a
rewrite.

```mermaid
classDiagram
    class IEmbeddingProvider {
        <<interface>>
        +EmbedAsync(text) float[]
    }
    IEmbeddingProvider <|.. OllamaEmbeddingProvider
    IEmbeddingProvider <|.. OpenAiEmbeddingProvider
    ChatService --> IEmbeddingProvider : depends on
```

:::note[Terminology]
- **Implement** an interface: provide its members.
- **Abstraction**: depending on *what* something does (interface), not *how* (class).
- **Loose coupling**: parts that can change independently because they only share an interface.
:::

:::tip[Where StudyApp uses this]
[Provider architecture overview](/doc/studyapp/latest/ai-providers/overview/): `IChatProvider`,
`IEmbeddingProvider` and `IVisionProvider`, each with an Ollama and an OpenAI-compatible
implementation. Also [Clean Architecture](/doc/studyapp/latest/architecture/clean-architecture/).
:::

## Exercises

1. Define `interface IGreeter { string Greet(string name); }` with two implementations
   (`EnglishGreeter`, `SwahiliGreeter`). Loop over a `IGreeter[]` and greet "Amina" with each.
2. Add a property `string Language { get; }` to the interface and pick a greeter by language
   from the array.
3. Make an abstract class `Reader` with `abstract string Read(string path)` and a concrete
   `public string ReadUpper(string path) => Read(path).ToUpper();`. Implement `FakeReader`.

<details>
<summary>Solutions</summary>

```csharp
IGreeter[] greeters = { new EnglishGreeter(), new SwahiliGreeter() };
foreach (var g in greeters) Console.WriteLine(g.Greet("Amina"));

// 2 — the same "pick by type" idea StudyApp uses for providers
IGreeter? sw = null;
foreach (var g in greeters) if (g.Language == "sw") { sw = g; break; }
Console.WriteLine(sw?.Greet("Amina"));

// 3
Console.WriteLine(new FakeReader().ReadUpper("notes.md"));

// ---- type declarations go after the top-level statements ----
interface IGreeter
{
    string Language { get; }
    string Greet(string name);
}
class EnglishGreeter : IGreeter { public string Language => "en"; public string Greet(string n) => $"Hello, {n}"; }
class SwahiliGreeter : IGreeter { public string Language => "sw"; public string Greet(string n) => $"Habari, {n}"; }

abstract class Reader
{
    public abstract string Read(string path);
    public string ReadUpper(string path) => Read(path).ToUpper();
}
class FakeReader : Reader { public override string Read(string path) => $"contents of {path}"; }
```

</details>
