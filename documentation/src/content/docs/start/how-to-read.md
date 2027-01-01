---
title: "How to read these docs"
description: "The reading order, the conventions used on every page, and how theory, code and labs fit together."
sidebar:
  order: 1
---

These docs teach AI integration **through one real codebase**: StudyApp. Instead of toy
snippets, every concept is tied to the exact file and function that implements it, so you
learn the theory *and* how a working system applies it.

## Who this is for

You are comfortable with C# (classes, interfaces, `async`/`await`, LINQ) and want to learn:

- the **AI theory** behind retrieval-augmented generation (RAG), from zero;
- how **ASP.NET Core, EF Core and Identity** are used to build a real API around it;
- how an **Angular** client integrates with that API.

Language and framework features are explained the first time they appear, with a short
"C# note" or "ASP.NET note" box. Skip them if you already know the feature.

## Reading order

Read chapters in order the first time. Each one builds on the previous.

| # | Chapter | You learn |
|---|---|---|
| 1 | AI fundamentals | The theory: LLMs, tokens, embeddings, vector search, chunking, RAG, hybrid search, prompting, vision |
| 2 | Stack & architecture | Every technology used, Clean Architecture, the solution layout, `Program.cs` line by line |
| 3 | AI providers | How the app talks to Ollama and OpenAI-compatible APIs through one abstraction |
| 4 | Indexing pipeline | How a note, drawing or PDF becomes searchable vectors, in the background |
| 5 | Retrieval | How a chat's scope becomes a security boundary and how the best passages are found |
| 6 | RAG chat | How the prompt is assembled, the model called, and citations persisted |
| 7 | Data & ownership | EF Core model, global query filters for per-user data, repositories, migrations |
| 8 | Auth & security | JWT, refresh-token rotation, lockout, rate limiting, roles, email flows |
| 9 | API surface | The response envelope, every controller and endpoint |
| 10 | Angular integration | How the client calls the API, its stores, the chat UI, and adding authentication |
| 11 | Run, test & operate | Docker, configuration, OpenTelemetry, the test suite, known gaps |

## Conventions on every page

**File references** are written as `Project/Folder/File.cs`, relative to the
`studyApp-api` repository root (or `ng-study-app/src/app/...` for Angular).

**Code is quoted from the repository** as of the `feat/auth-hardening` branch
(commit `0047d41`). If the code changes later, the file path still tells you where to look.

**Walkthroughs** use one of two forms:

- *Line by line*: the code is split into small pieces, each followed by an explanation.
  Used for the core AI and security logic.
- *Function by function*: each method is summarised (inputs, outputs, side effects, why).
  Used for controllers, repositories and UI services.

**Callout boxes** mean:

:::note[C# / framework note]
A language or framework feature explained the first time it appears.
:::

:::tip[Design decision]
Why the code is written this way, and what the alternative would cost.
:::

:::caution[Gap or bug]
Something in the current code that is incomplete or wrong. These are collected in
[Known gaps & review findings](../../operations/known-gaps/).
:::

## The labs

Chapters 1, 3, 4, 5 and 6 end with a **standalone lab**: a small project you build from an
empty folder, outside StudyApp. The labs use the same ideas with less code, so you can see
the pattern without the rest of the application around it. Each lab lists what you need
(.NET 10 SDK, Docker for Postgres, Ollama) and ends with "how StudyApp does it" so you can
compare your version with the real one.

| Lab | Builds |
|---|---|
| [Lab 1](../../ai-fundamentals/lab-first-ai-calls/) | A console app that chats with a local model and compares sentences by embedding similarity |
| [Lab 2](../../ai-providers/lab-provider-abstraction/) | A provider abstraction that switches between Ollama and any OpenAI-compatible API by config |
| [Lab 3](../../indexing/lab-background-indexer/) | A background indexer: `Channel<T>` + worker + chunker + pgvector storage |
| [Lab 4](../../retrieval/lab-hybrid-search/) | Hybrid vector + full-text search in Postgres with reciprocal rank fusion |
| [Lab 5](../../chat/lab-mini-rag-api/) | A minimal RAG chat API that answers with `[S1]` citations |
| [Lab 6](../../indexing/lab-vision-captioner/) | An image captioner that turns diagrams into searchable text |

## Prerequisites for running anything

- .NET 10 SDK
- Docker Desktop (Postgres 17 + pgvector runs in a container)
- [Ollama](https://ollama.com) running locally, with `ollama pull embeddinggemma:300m-qat-q4_0` and a
  chat model (for example `ollama pull llama3.2`)
- Node.js 22+ for the Angular client
