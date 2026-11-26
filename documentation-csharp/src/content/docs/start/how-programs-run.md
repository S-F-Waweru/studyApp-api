---
title: "How a C# program runs"
description: "Source code, the compiler, IL, the runtime and JIT — and the shape of a C# file: top-level statements, statements, comments and the Main method."
sidebar:
  order: 3
---

## From text to running program

```mermaid
flowchart LR
    A["Program.cs<br/>(your text)"] -- "dotnet build<br/>C# compiler (Roslyn)" --> B["hello.dll<br/>(IL bytecode)"]
    B -- "dotnet run<br/>.NET runtime (CLR)" --> C["JIT compiles IL<br/>to machine code"]
    C --> D["Your program runs"]
```

1. The **compiler** checks your code (types, syntax) and translates it into **IL**
   (Intermediate Language), stored in a `.dll` file.
2. The **runtime** (CLR) loads the IL and the **JIT** (just-in-time compiler) turns it into
   machine code for your CPU as it runs.
3. The runtime also manages memory for you. A **garbage collector** frees objects you no longer
   use.

Because of step 1, many mistakes are caught **before** the program runs. That's a big
difference from Python or JavaScript.

## Statements, blocks and comments

```csharp
// a single-line comment
/* a multi-line
   comment */

Console.WriteLine("one");      // a statement ends with ;
Console.WriteLine("two");

if (DateTime.Now.Hour < 12)    // braces group statements into a block
{
    Console.WriteLine("Good morning");
}
```

- C# is **case-sensitive**: `Console` works, `console` doesn't.
- Whitespace and line breaks don't matter to the compiler, but they matter a lot to readers.

## Top-level statements vs. `Main`

Modern C# lets `Program.cs` contain statements directly. These are **top-level statements**.
The compiler wraps them in a hidden `Main` method, the program's entry point. Older code (and
many tutorials) spell it out:

```csharp
namespace Hello;

class Program
{
    static void Main(string[] args)
    {
        Console.WriteLine("Hello, World!");
    }
}
```

Both are the same program. StudyApp's `Program.cs` uses top-level statements:

```csharp
var builder = WebApplication.CreateBuilder(args);
// ... registrations ...
var app = builder.Build();
app.Run();
```

`args` is still available. It holds the command-line arguments.

:::tip[Where StudyApp uses this]
[Program.cs, line by line](/doc/studyapp/latest/architecture/program-cs/) is a top-level-statement
file of ~360 lines.
:::

## Exercises

1. Rewrite your "Hello" program in the classic `class Program { static void Main… }` form and
   check it still runs.
2. Print how many command-line arguments were passed: `dotnet run -- a b c` should print `3`.

<details>
<summary>Solutions</summary>

```csharp
// 2 — top-level statements
Console.WriteLine(args.Length);
```

`--` tells `dotnet run` that everything after it belongs to your program, not to `dotnet`.

</details>
