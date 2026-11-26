---
title: "Namespaces, files & access modifiers"
description: "Organising code into files, namespaces and projects; using directives; public, private, protected, internal and sealed."
sidebar:
  order: 4
---

## One type per file, folders mirror namespaces

```text
MyApp/
├── Program.cs
├── Notes/
│   ├── Note.cs              namespace MyApp.Notes;
│   └── NoteService.cs       namespace MyApp.Notes;
└── Storage/
    └── FileStorage.cs       namespace MyApp.Storage;
```

```csharp
// Notes/Note.cs
namespace MyApp.Notes;              // file-scoped namespace: applies to the whole file

public class Note
{
    public string Title { get; set; } = "";
}
```

```csharp
// Program.cs
using MyApp.Notes;                  // import the namespace

var note = new Note { Title = "Week 3" };
```

A **namespace** groups related types and prevents name clashes (`MyApp.Notes.Note` vs
`OtherLib.Note`). `using` lets you write the short name. With `ImplicitUsings`, common ones like
`System` and `System.Linq` are already imported.

**Alias** a name to resolve a clash: `using Vector = Pgvector.Vector;`. StudyApp does exactly
this, because `System.Numerics` also has a `Vector`.

## Access modifiers

| Modifier | Visible from |
|---|---|
| `public` | Anywhere |
| `private` | Only inside the same class (default for members) |
| `protected` | The class and its subclasses |
| `internal` | Anywhere in the same **project** (default for top-level types) |
| `private protected` / `protected internal` | Combinations (rare) |

```csharp
public class AppDbContext
{
    private readonly ICurrentUser? _currentUser;          // implementation detail
    internal int OwnershipFilterSuspensions { get; set; } // only this project may change it
    public DbSet<Note> Notes => Set<Note>();              // the public API
}
```

**Make things as private as possible.** The less is public, the less can break when you change
the code.

`sealed` prevents inheritance (`public sealed class HttpContextCurrentUser`). It's a signal that
"this isn't designed to be extended".

## Projects and solutions

A **project** (`.csproj`) compiles into one assembly (`.dll`). A **solution** (`.sln` / `.slnx`)
groups projects. Projects reference each other:

```bash
dotnet new sln -n MyApp
dotnet new classlib -n MyApp.Domain
dotnet new webapi  -n MyApp.Api
dotnet sln add MyApp.Domain MyApp.Api
dotnet add MyApp.Api reference MyApp.Domain
```

StudyApp has five projects (Domain, Application, Infrastructure, Api, Tests), and **who may
reference whom** is its architecture.

:::tip[Where StudyApp uses this]
[Solution tour](/doc/studyapp/latest/architecture/solution-tour/) shows every folder and namespace.
[Clean Architecture](/doc/studyapp/latest/architecture/clean-architecture/) explains the project
references.
:::

## Exercises

1. Create a solution with a class library `Study.Core` (containing `namespace Study.Core;` and a
   `public class Note`) and a console app `Study.Cli` that references it and prints a note.
2. Make `Note.Title`'s setter `private` and add a constructor `Note(string title)`. What happens to
   `new Note { Title = "x" }`?
3. Change `public class Note` to `internal class Note`. What error does `Study.Cli` get?

<details>
<summary>Solutions</summary>

```bash
dotnet new sln -n Study
dotnet new classlib -n Study.Core
dotnet new console -n Study.Cli
dotnet sln add Study.Core Study.Cli
dotnet add Study.Cli reference Study.Core
```

2. `new Note { Title = "x" }` no longer compiles (error CS0272: the setter is inaccessible).
   Use `new Note("x")`.
3. CS0122: `'Note' is inaccessible due to its protection level`. `internal` types are visible only
   inside `Study.Core`.

</details>
