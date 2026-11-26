---
title: "Set up your machine"
description: "Install the .NET 10 SDK and an editor, create and run your first console project, and learn the handful of dotnet commands you will use every day."
sidebar:
  order: 2
---

## 1. Install the .NET SDK

Download the **.NET 10 SDK** from <https://dotnet.microsoft.com/download> and install it.
Then open a terminal (PowerShell, Terminal or Git Bash) and check:

```bash
dotnet --version
# 10.0.xxx
```

:::note[Terminology]
- **.NET** is the platform: a runtime that runs your programs, plus a huge standard library.
- **C#** (pronounced "C sharp") is the language you write.
- The **SDK** (Software Development Kit) is the runtime plus the tools to build programs, mainly
  the `dotnet` command.
:::

## 2. Install an editor

Pick one:

| Editor | Notes |
|---|---|
| **Visual Studio Code** + the *C# Dev Kit* extension | Free, light, works everywhere |
| **JetBrains Rider** | Powerful IDE, free for non-commercial use |
| **Visual Studio 2022+** (Windows) | Full IDE, Community edition is free |

## 3. Your first program

```bash
mkdir hello && cd hello
dotnet new console
dotnet run
```

Output:

```text
Hello, World!
```

`dotnet new console` created two files:

```text
hello/
├── hello.csproj    # the project file: what to build and with which settings
└── Program.cs      # your code
```

`Program.cs` contains a single line:

```csharp
Console.WriteLine("Hello, World!");
```

Change the text, save, and run `dotnet run` again.

## 4. The project file

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
```

| Setting | Meaning |
|---|---|
| `OutputType Exe` | Build a runnable program (not a library) |
| `TargetFramework net10.0` | Which .NET version to target |
| `ImplicitUsings` | Automatically import common namespaces (`System`, `System.Linq`, …) |
| `Nullable` | Turn on null-safety checks (chapter 3) |

StudyApp's projects use exactly these settings.

## 5. Commands you'll use daily

| Command | Does |
|---|---|
| `dotnet new console` / `dotnet new web` / `dotnet new classlib` / `dotnet new xunit` | Create a project from a template |
| `dotnet run` | Build and run |
| `dotnet build` | Compile only, which shows errors |
| `dotnet watch run` | Re-run automatically when you save |
| `dotnet add package <Name>` | Add a library from NuGet (chapter 7) |
| `dotnet test` | Run tests |

:::tip[Where StudyApp uses this]
StudyApp is built and run with these same commands: `dotnet build studyApp.slnx`,
`dotnet run --project StudyApp.Api`, `dotnet test`. See
[Running locally](/doc/studyapp/latest/operations/running-locally/).
:::

## Exercises

1. Make the program print your name and today's date. (Hint: `DateTime.Now`.)
2. Run `dotnet watch run`, change the message, save, and watch it re-run.
3. Introduce a mistake (delete the `;`), run `dotnet build`, and read the error. Which line and
   error code does it report?

<details>
<summary>Solutions</summary>

```csharp
Console.WriteLine("My name is Amina");
Console.WriteLine($"Today is {DateTime.Now:dddd, d MMMM yyyy}");
```

Exercise 3: you'll see something like `Program.cs(1,40): error CS1002: ; expected`, meaning
file `Program.cs`, line 1, column 40.

</details>
