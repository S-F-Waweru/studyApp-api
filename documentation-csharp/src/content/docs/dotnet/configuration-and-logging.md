---
title: "Configuration, secrets & logging"
description: "appsettings.json, environments, environment variables with double underscores, binding config to classes, user secrets, and structured logging with ILogger."
sidebar:
  order: 3
---

## `appsettings.json`

Web projects read settings from JSON files:

```json
{
  "ConnectionStrings": { "Default": "Host=localhost;Port=5433;Database=studyapp;Username=postgres;Password=postgres" },
  "Jwt": { "Issuer": "studyapp-api", "AccessTokenMinutes": 15 },
  "Ai": { "ChatModel": "llama3.2", "EmbeddingModel": "nomic-embed-text" }
}
```

```csharp
var builder = WebApplication.CreateBuilder(args);

string? conn = builder.Configuration.GetConnectionString("Default");
string? model = builder.Configuration["Ai:ChatModel"];                       // ':' = nesting
int minutes = builder.Configuration.GetValue("Jwt:AccessTokenMinutes", 15);  // with default
```

## Layers: later sources override earlier ones

```mermaid
flowchart LR
    A["appsettings.json"] --> B["appsettings.{Environment}.json"] --> C["user secrets<br/>(Development)"] --> D["environment variables"] --> E["command line"]
```

**Environment variables** use `__` (double underscore) for nesting:

```bash
Ai__ChatModel=llama3.2              # overrides "Ai": { "ChatModel": ... }
ConnectionStrings__Default="Host=db;..."
ASPNETCORE_ENVIRONMENT=Development  # picks appsettings.Development.json
```

That's how Docker Compose configures StudyApp without editing files.

## Binding a section to a class

```csharp
public class JwtOptions
{
    public string Issuer { get; set; } = "studyapp-api";
    public int AccessTokenMinutes { get; set; } = 15;
    public string SigningKey { get; set; } = "";
}

var jwt = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
builder.Services.AddSingleton(jwt);     // inject JwtOptions anywhere
```

The idiomatic alternative is `builder.Services.Configure<JwtOptions>(section)` and injecting
`IOptions<JwtOptions>`.

## Secrets don't belong in files you commit

```bash
dotnet user-secrets init
dotnet user-secrets set "Jwt:SigningKey" "a-long-random-string-of-at-least-32-bytes"
```

User secrets are stored **outside** the project folder and loaded only in Development. In
production, use environment variables or a secret store.

## Logging with `ILogger<T>`

```csharp
public class Indexer(ILogger<Indexer> logger)
{
    public void Run(Guid sourceId, int count)
    {
        logger.LogInformation("Indexed {Count} chunks for {SourceId}", count, sourceId);
        logger.LogWarning("Extraction failed for {SourceId}: {Reason}", sourceId, "unsupported");
    }
}
```

- Inject `ILogger<YourClass>`. The type parameter becomes the log **category**.
- Levels: `Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical`. The minimum level is set in
  `appsettings.json` under `Logging:LogLevel`.
- Use **message templates** with `{Placeholders}`, not string interpolation. The values are kept
  as **structured fields**, which you can search in tools like SigNoz or Seq
  (`SourceId = 3f1c…`).

:::caution[Don't use Console.WriteLine in apps]
It ignores log levels and structure and can't be routed to monitoring. Use `ILogger`.
:::

:::tip[Where StudyApp uses this]
[Docker & configuration reference](/doc/studyapp/latest/operations/docker-and-config/) lists
every key. [Observability](/doc/studyapp/latest/operations/observability/) shows the structured logs
in practice.
:::

## Exercises

1. Create `dotnet new web`, add `"Greeting": { "Text": "Hello" }` to `appsettings.json`, and return
   it from `app.MapGet("/", (IConfiguration c) => c["Greeting:Text"])`.
2. Override it with an environment variable when running (`Greeting__Text=Habari dotnet run`).
3. Inject `ILogger<Program>` into the endpoint and log the greeting with a template.

<details>
<summary>Solutions</summary>

```csharp
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/", (IConfiguration config, ILogger<Program> logger) =>
{
    var text = config["Greeting:Text"] ?? "(none)";
    logger.LogInformation("Serving greeting {Greeting}", text);
    return text;
});

app.Run();
```

```bash
# bash / Git Bash
Greeting__Text=Habari dotnet run
# PowerShell
$env:Greeting__Text="Habari"; dotnet run
```

</details>
