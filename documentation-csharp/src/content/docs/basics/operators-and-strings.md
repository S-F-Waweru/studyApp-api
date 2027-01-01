---
title: "Operators & strings"
description: "Arithmetic, comparison and logical operators, null operators (?? ?. ??=), string interpolation, verbatim and raw strings, and the most useful string methods."
sidebar:
  order: 2
---

## Arithmetic and assignment

```csharp
int x = 10;
x = x + 5;    // 15
x += 5;       // 20  (same as x = x + 5)
x++;          // 21
int r = 17 % 5;   // 2  (remainder)
```

## Comparison and logic

```csharp
bool adult = age >= 18;
bool same = a == b;          // equality
bool different = a != b;

bool canEnter = adult && hasTicket;   // AND: both true
bool discount = isStudent || isSenior; // OR: either true
bool closed = !isOpen;                 // NOT
```

`&&` and `||` **short-circuit**: in `user != null && user.IsAdmin`, the right side isn't
evaluated when `user` is `null`, so there's no crash.

## Null operators: you'll see these everywhere

```csharp
string? nickname = null;

string display = nickname ?? "anonymous";   // ?? : use the right side if the left is null
int? length = nickname?.Length;             // ?. : null if nickname is null, instead of crashing
nickname ??= "guest";                       // ??= : assign only if currently null
```

These three operators appear constantly in StudyApp:

```csharp
var otelEndpoint = builder.Configuration["Otel:Endpoint"] ?? "http://localhost:4317";
return result?.Message.Content ?? throw new InvalidOperationException("Empty response");
_cached ??= await LoadAsync();
```

## The conditional (ternary) operator

```csharp
string label = score >= 0.55 ? "relevant" : "ignore";
```

`condition ? valueIfTrue : valueIfFalse` is an `if/else` that produces a value.

## Strings

### Interpolation

```csharp
string name = "Amina";
int count = 3;
Console.WriteLine($"Hello {name}, you have {count} new notes.");
Console.WriteLine($"Score: {0.83456:F2}");     // format specifier → 0.83
Console.WriteLine($"[S{count}]");              // [S3] — how StudyApp builds citation labels
```

### Escapes, verbatim and raw strings

```csharp
string path1 = "C:\\files\\notes.txt";   // \\ = one backslash, \n = newline, \" = quote
string path2 = @"C:\files\notes.txt";    // verbatim: backslashes are literal
string prompt = """
    You are a study assistant.
    Cite every claim like [S1].
    """;                                   // raw string: multi-line, no escaping needed
```

Raw string literals (`"""`) are how StudyApp stores its AI prompt texts.

### Useful methods

```csharp
string s = "  Kubernetes Networking  ";

s.Trim();                       // "Kubernetes Networking"
s.ToLowerInvariant();           // "  kubernetes networking  "
s.Contains("Net");              // true
s.StartsWith("  Kube");         // true
s.Replace("Networking", "Storage");
s.Trim().Split(' ');            // ["Kubernetes", "Networking"]
string.Join(" > ", new[] { "A", "B", "C" });   // "A > B > C"
string.IsNullOrWhiteSpace(s);   // false
s.Length;                       // 25
```

:::caution[Strings are immutable]
`s.Trim()` returns a **new** string. It doesn't change `s`. Write `s = s.Trim();` to keep the
result.
:::

:::note[Building big strings]
Concatenating in a loop (`text += part`) creates a new string each time. For many pieces, use
`System.Text.StringBuilder` (`sb.Append(...)`, then `sb.ToString()`), as StudyApp's chunker does.
:::

:::tip[Where StudyApp uses this]
The system prompt is assembled with `string.Join`, interpolation and `Replace`. See
[SystemPromptBuilder](/doc/studyapp/latest/chat/system-prompt/).
:::

## Exercises

1. Given `string heading = "networking"` and `string title = "Kubernetes"`, print
   `Kubernetes > Networking` (capitalise the first letter of heading).
2. Write `string Mask(string? key)` logic inline: `null` or empty → `"(none)"`, ≤ 4 chars →
   `"••••"`, otherwise `"••••"` plus the last 4 characters.
3. Print `[S1]`, `[S2]` and `[S3]` using a loop and interpolation.

<details>
<summary>Solutions</summary>

```csharp
// 1
string heading = "networking", title = "Kubernetes";
string capital = char.ToUpper(heading[0]) + heading.Substring(1);
Console.WriteLine($"{title} > {capital}");

// 2
string? key = "sk-abcdef1234";
string masked = string.IsNullOrEmpty(key) ? "(none)"
              : key.Length <= 4 ? "••••"
              : "••••" + key.Substring(key.Length - 4);
Console.WriteLine(masked);   // ••••1234   (StudyApp writes key[^4..], see chapter 3)

// 3
for (int i = 1; i <= 3; i++) Console.WriteLine($"[S{i}]");
```

</details>
