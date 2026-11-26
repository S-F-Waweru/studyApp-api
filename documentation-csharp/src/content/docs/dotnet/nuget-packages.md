---
title: "NuGet packages"
description: "Adding libraries with dotnet add package, how PackageReference works, versions and restore, and the main packages behind StudyApp."
sidebar:
  order: 1
---

**NuGet** is .NET's package manager. Packages are libraries other people published at
<https://www.nuget.org>.

```bash
dotnet add package Markdig                     # latest stable version
dotnet add package Npgsql.EntityFrameworkCore.PostgreSQL --version 10.0.3
dotnet remove package Markdig
dotnet list package                            # what's installed
dotnet list package --outdated
```

`dotnet add package` writes a line into your `.csproj`:

```xml
<ItemGroup>
  <PackageReference Include="Markdig" Version="1.4.2" />
</ItemGroup>
```

On `dotnet build` (or `dotnet restore`), NuGet downloads packages into a global cache and makes
them available to your code. You then import their namespaces with `using Markdig;`.

## Packages vs. the framework

Much of what you need is **already in .NET**: collections, LINQ, files, `HttpClient`, JSON
(`System.Text.Json`), `Channel<T>`. Web projects (`Sdk="Microsoft.NET.Sdk.Web"`) also include
ASP.NET Core. Add a package only when the framework doesn't cover it.

## The packages behind StudyApp (and why)

| Package | Purpose |
|---|---|
| `Microsoft.EntityFrameworkCore` + `Npgsql.EntityFrameworkCore.PostgreSQL` | Database access (chapter 9) |
| `Pgvector`, `Pgvector.EntityFrameworkCore` | Store and search AI embeddings in Postgres |
| `Microsoft.AspNetCore.Identity.EntityFrameworkCore` | User accounts and passwords |
| `Microsoft.AspNetCore.Authentication.JwtBearer` | Login tokens |
| `PdfPig`, `DocumentFormat.OpenXml`, `ClosedXML`, `Markdig` | Read PDF, Word/PowerPoint, Excel and Markdown files |
| `OpenTelemetry.*` | Traces, metrics and logs |
| `Scalar.AspNetCore` | Interactive API documentation page |
| `xunit`, `Microsoft.EntityFrameworkCore.InMemory` | Tests |

:::tip[Where StudyApp uses this]
[The technology stack](/doc/studyapp/latest/architecture/tech-stack/) lists every package and
where it's used.
:::

## Exercises

1. In a console project, add `Markdig` and print `Markdig.Markdown.ToHtml("# Hello **world**")`.
2. Add `Humanizer` and print `TimeSpan.FromMinutes(90).Humanize()`.
3. Open your `.csproj` and find both `PackageReference` lines. Remove one with `dotnet remove package`.

<details>
<summary>Solutions</summary>

```bash
dotnet add package Markdig
dotnet add package Humanizer
```

```csharp
using Humanizer;
Console.WriteLine(Markdig.Markdown.ToHtml("# Hello **world**"));   // <h1>Hello <strong>world</strong></h1>
Console.WriteLine(TimeSpan.FromMinutes(90).Humanize());             // "1 hour"
```

</details>
