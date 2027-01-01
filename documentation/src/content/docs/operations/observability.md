---
title: "Observability with OpenTelemetry"
description: "Traces, metrics and logs exported over OTLP to SigNoz — what is instrumented, how to read a chat request trace, and what to add for AI-specific visibility."
sidebar:
  order: 3
---

## What's wired

```csharp
builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("studyapp-api"))
    .WithTracing(t => t
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddEntityFrameworkCoreInstrumentation()
        .AddNpgsql()
        .AddOtlpExporter(o => o.Endpoint = new Uri(otelEndpoint)))
    .WithMetrics(m => m
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddRuntimeInstrumentation()
        .AddOtlpExporter(o => o.Endpoint = new Uri(otelEndpoint)));

builder.Logging.AddOpenTelemetry(l => { l.IncludeFormattedMessage = true; l.IncludeScopes = true; l.AddOtlpExporter(...); });
```

| Signal | Sources | Use |
|---|---|---|
| **Traces** | incoming HTTP, outgoing `HttpClient`, EF Core, Npgsql | "Why was this answer slow?" |
| **Metrics** | request rates/durations, outgoing HTTP durations, GC, thread pool | Dashboards, alerts |
| **Logs** | every `ILogger` call, with structured fields and scopes | Worker failures, extraction errors |

Export goes to `Otel:Endpoint` (OTLP gRPC, default `localhost:4317`), for example a local
**SigNoz** or any OpenTelemetry Collector. With nothing listening, exports fail in the background
and the app keeps working.

## Reading a chat trace

A `POST /api/chat/sessions/{id}/messages` trace looks like this:

```text
POST /api/chat/sessions/{id}/messages                         4.82 s
├─ SELECT ChatSessions + Targets                                 3 ms
├─ INSERT ChatMessages (user)                                    4 ms
├─ SELECT Workspaces / Folders (scope resolution)                6 ms
├─ WITH RECURSIVE … (folder CTE)                                 2 ms
├─ POST http://localhost:11434/api/embeddings                   48 ms   ← embed question
├─ SELECT … ORDER BY "Embedding" <=> @p LIMIT 24                21 ms   ← vector search
├─ SELECT … to_tsvector … @@ websearch_to_tsquery …             12 ms   ← keyword search
├─ SELECT ChatMessages (history)                                 2 ms
├─ SELECT AiSettings / Workspaces (prompt)                       3 ms
├─ POST http://localhost:11434/api/chat                       4.69 s   ← the model
└─ INSERT ChatMessages (assistant + SourcesJson)                 5 ms
```

Almost all latency is usually the chat model. The trace proves it, so you know whether to tune
retrieval (milliseconds) or switch models, enable streaming, or shrink the prompt (seconds).

Indexing runs in the background worker, **outside** any HTTP request. Its HTTP and SQL calls
appear as separate root traces. Wrapping `ProcessAsync` in an `Activity` would group them per
event:

```csharp
private static readonly ActivitySource Source = new("StudyApp.Indexing");
// in ProcessAsync:
using var activity = Source.StartActivity("index " + domainEvent.SourceType);
activity?.SetTag("source.id", domainEvent.SourceId);
// and register: tracing.AddSource("StudyApp.Indexing")
```

## AI-specific signals worth adding

| Signal | How | Why |
|---|---|---|
| Prompt/completion tokens per message | Map `usage` (OpenAI) or `prompt_eval_count`/`eval_count` (Ollama) and log them | Cost and context-window pressure |
| Retrieval scores | Log top vector cosine and the number of hits per list | Tune `MinScore`. Detect "no keyword hits" |
| Indexing duration and chunk counts | Histogram per source type | Spot slow formats |
| Caption failures | `ImageCaptioner` currently swallows them. Log at Warning | Silent loss of diagram search |
| `(Assistant unavailable)` rate | Counter | Provider health |

The OpenTelemetry **GenAI semantic conventions** (`gen_ai.request.model`, `gen_ai.usage.input_tokens`,
…) give these standard names, so dashboards work across providers.
