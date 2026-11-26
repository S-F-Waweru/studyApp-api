---
title: "Concept map: this guide → StudyApp"
description: "Every concept from this guide mapped to the lesson that teaches it and the StudyApp AI documentation page that uses it."
sidebar:
  order: 2
---

Use this table while reading the StudyApp docs: when a page uses something unfamiliar, jump back
to the lesson.

| Concept | Learn it here | Used in StudyApp |
|---|---|---|
| `dotnet` CLI, `.csproj` | [Set up your machine](../../start/setup/) | [Running locally](/doc/studyapp/latest/operations/running-locally/) |
| Top-level statements | [How a C# program runs](../../start/how-programs-run/) | [Program.cs](/doc/studyapp/latest/architecture/program-cs/) |
| Types, `float[]`, `Guid`, `DateTime` | [Variables & types](../../basics/variables-and-types/) | [Domain model](/doc/studyapp/latest/architecture/domain-model/) |
| `??`, `?.`, interpolation, raw strings | [Operators & strings](../../basics/operators-and-strings/) | [System prompt](/doc/studyapp/latest/chat/system-prompt/) |
| Loops, `break`/`continue` | [Decisions & loops](../../basics/control-flow/) | [Retrieval service](/doc/studyapp/latest/retrieval/retrieval-service/) |
| Local functions, expression bodies | [Methods](../../basics/methods/) | [Chunker](/doc/studyapp/latest/indexing/chunker/) |
| Classes, constructors, `readonly` | [Classes & objects](../../oop/classes-and-objects/) | [CRUD services](/doc/studyapp/latest/api/application-services/) |
| Enums, nullable value types | [Value vs. reference](../../oop/value-and-reference/) | [Index statuses](/doc/studyapp/latest/indexing/overview/#index-statuses) |
| Interfaces, polymorphism | [Interfaces & inheritance](../../oop/interfaces-and-inheritance/) | [Provider architecture](/doc/studyapp/latest/ai-providers/overview/) |
| Namespaces, projects, access modifiers | [Namespaces & access](../../oop/namespaces-and-access/) | [Solution tour](/doc/studyapp/latest/architecture/solution-tour/), [Clean Architecture](/doc/studyapp/latest/architecture/clean-architecture/) |
| `string?`, `default!` | [Nullable reference types](../../modern/nullable-reference-types/) | [Domain model](/doc/studyapp/latest/architecture/domain-model/) |
| Records, `with` | [Records](../../modern/records/) | [Endpoint reference](/doc/studyapp/latest/api/endpoint-reference/) |
| Pattern matching, switch expressions | [Pattern matching](../../modern/pattern-matching/) | [Extraction](/doc/studyapp/latest/indexing/extraction/) |
| Tuples, ranges, extension methods | [Tuples, ranges & extensions](../../modern/tuples-ranges-and-extensions/) | [Provider config records](/doc/studyapp/latest/ai-providers/overview/#the-config-records) |
| Generics | [Generics](../../modern/generics/) | [Response envelope](/doc/studyapp/latest/api/envelope-and-errors/) |
| `List`, `Dictionary`, `HashSet`, `yield` | [Collections](../../collections-linq/collections/) | [Scope resolver](/doc/studyapp/latest/retrieval/scope-resolver/) |
| Lambdas, `Func` | [Lambdas & delegates](../../collections-linq/lambdas-and-delegates/) | [Program.cs](/doc/studyapp/latest/architecture/program-cs/) |
| LINQ, `GroupBy`, `SelectMany` | [LINQ](../../collections-linq/linq/) | [Reciprocal rank fusion](/doc/studyapp/latest/retrieval/retrieval-service/#step-1-reciprocal-rank-fusion) |
| Exceptions, `when` filters | [Exceptions](../../errors/exceptions/) | [Envelope & errors](/doc/studyapp/latest/api/envelope-and-errors/), [Chat service](/doc/studyapp/latest/chat/chat-service/) |
| `using`, streams, files | [using & files](../../errors/using-and-disposal/) | [File storage](/doc/studyapp/latest/data/file-storage/) |
| `async`/`await`, `Task.WhenAll` | [async & await](../../async/async-await/) | everywhere, e.g. [Ollama providers](/doc/studyapp/latest/ai-providers/ollama/) |
| `CancellationToken`, timeouts | [Cancellation & timeouts](../../async/cancellation-and-timeouts/) | [The worker](/doc/studyapp/latest/indexing/worker/) |
| `Channel<T>`, `await foreach` | [Background work](../../async/background-work/) | [Events & channels](/doc/studyapp/latest/indexing/events-and-channels/) |
| NuGet | [NuGet packages](../../dotnet/nuget-packages/) | [Tech stack](/doc/studyapp/latest/architecture/tech-stack/) |
| DI, lifetimes, `IServiceScopeFactory` | [Dependency injection](../../dotnet/dependency-injection/) | [Program.cs](/doc/studyapp/latest/architecture/program-cs/), [C# patterns](/doc/studyapp/latest/architecture/csharp-patterns/) |
| Configuration, secrets, `ILogger` | [Configuration & logging](../../dotnet/configuration-and-logging/) | [Docker & config](/doc/studyapp/latest/operations/docker-and-config/) |
| `HttpClient`, JSON | [HttpClient & JSON](../../dotnet/http-and-json/) | [OpenAI-compatible providers](/doc/studyapp/latest/ai-providers/openai-compatible/) |
| Minimal APIs, HTTP status codes | [Your first web API](../../aspnet/first-web-api/) | [Endpoint reference](/doc/studyapp/latest/api/endpoint-reference/) |
| Controllers | [Controllers](../../aspnet/controllers/) | [Controllers, function by function](/doc/studyapp/latest/api/controllers/) |
| Middleware, `BackgroundService` | [Middleware & hosting](../../aspnet/middleware-and-hosting/) | [Pipeline order](/doc/studyapp/latest/architecture/program-cs/#20-the-middleware-pipeline) |
| JWT, `[Authorize]`, roles | [Auth concepts](../../aspnet/auth-concepts/) | [Auth overview](/doc/studyapp/latest/auth/overview/) |
| `DbContext`, entities | [DbContext & entities](../../efcore/dbcontext-and-entities/) | [AppDbContext](/doc/studyapp/latest/data/appdbcontext-and-ownership/) |
| LINQ-to-SQL, `Include`, query filters | [Querying](../../efcore/querying/) | [Search queries](/doc/studyapp/latest/retrieval/search-queries/) |
| Migrations | [Migrations](../../efcore/migrations/) | [StudyApp migrations](/doc/studyapp/latest/data/migrations/) |
