---
title: "Readiness checklist"
description: "Check you can read the StudyApp AI documentation: a self-assessment per chapter, a code-reading test with answers, and where to go next."
sidebar:
  order: 1
---

You're ready for the [StudyApp AI integration docs](/doc/studyapp/latest/) when you can tick most
of these boxes.

## Self-assessment

**Language**
- [ ] I can explain `var`, `const`, `string?` vs `string`, and `int?`.
- [ ] I can write a class with properties, a constructor taking dependencies, and `readonly` fields.
- [ ] I know what an interface is and why code should depend on one.
- [ ] I can read `record NoteDto(Guid Id, string Title)` and use `with`.
- [ ] I can read `x switch { … }`, `is not { } y`, `?.`, `??` and `??=`.
- [ ] I can read and write LINQ chains (`Where`, `Select`, `OrderBy`, `GroupBy`, `Sum`).
- [ ] I know what `async`/`await`, `Task<T>` and `CancellationToken` are for.

**.NET & web**
- [ ] I can add a NuGet package and read a `.csproj`.
- [ ] I can register services with the right lifetime and explain why a singleton can't hold a `DbContext`.
- [ ] I can read config from `appsettings.json` and override it with `Section__Key` env vars.
- [ ] I can call an HTTP JSON API with `HttpClient` and map the response to a record.
- [ ] I can build a small API (minimal or controllers) and choose correct status codes.
- [ ] I can explain authentication vs authorization, and what a JWT carries.
- [ ] I can create an EF Core entity, a migration, and query with `Include`/`AsNoTracking`.

## Code-reading test

Read this (simplified from StudyApp) and answer the questions.

```csharp
public class ConfiguredEmbeddingService : IEmbeddingService
{
    private readonly IAiSettingsRepository _settings;
    private readonly IEnumerable<IEmbeddingProvider> _providers;

    public ConfiguredEmbeddingService(IAiSettingsRepository settings, IEnumerable<IEmbeddingProvider> providers)
    {
        _settings = settings;
        _providers = providers;
    }

    public async Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
    {
        var config = (await _settings.GetAsync()).ToEmbeddingConfig();

        var provider = _providers.FirstOrDefault(p => p.ProviderType == config.Provider)
            ?? throw new InvalidOperationException($"No embedding provider registered for '{config.Provider}'");

        var embedding = await provider.EmbedAsync(config, text, ct);

        if (embedding.Length != 768)
            throw new InvalidOperationException($"Expected 768 dimensions, got {embedding.Length}.");

        return embedding;
    }
}
```

1. How does this class get its dependencies?
2. Why `IEnumerable<IEmbeddingProvider>` instead of a single provider?
3. What does `?? throw` do on the `FirstOrDefault` line?
4. Is `ToEmbeddingConfig()` a method of the settings class? How else could it be called like that?
5. What does `ct` do, and what happens if the caller doesn't pass one?
6. When does the second `throw` happen, and why is that check useful?

<details>
<summary>Answers</summary>

1. **Constructor injection.** The DI container passes them in, and they're stored in `readonly` fields.
2. Several providers (Ollama, OpenAI-compatible) are registered under one interface. The class
   picks one at runtime by `ProviderType`, so the AI vendor can change through settings.
3. If `FirstOrDefault` returns `null`, a **throw expression** raises an exception instead of
   assigning null.
4. Probably not. It's most likely an **extension method** (`static … ToEmbeddingConfig(this AiSettings s)`).
5. It's a **cancellation token** passed down to the HTTP call so the work can stop. `= default`
   means "never cancelled" when omitted.
6. When the model returns a vector of the wrong size. The database column is `vector(768)`, so
   failing early gives a clear message instead of a confusing database error.

</details>

If those answers made sense, you're ready.

## Where to go next

1. Read [How to read the StudyApp docs](/doc/studyapp/latest/start/how-to-read/).
2. Do [StudyApp Lab 1: first AI calls](/doc/studyapp/latest/ai-fundamentals/lab-first-ai-calls/). It
   uses `HttpClient`, records and LINQ from this guide.
3. Keep the [concept map](../concept-map/) open as you go.
