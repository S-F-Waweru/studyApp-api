---
title: "HttpClient & JSON"
description: "Calling web APIs with HttpClient, sending and reading JSON with System.Text.Json, anonymous objects as request bodies, JsonPropertyName, headers, errors, and IHttpClientFactory — the exact skills used to call AI models."
sidebar:
  order: 4
---

Every AI model StudyApp uses (Ollama, OpenAI…) is reached over **HTTP with JSON**. This lesson is
the bridge to AI integration.

## JSON in 30 seconds

```json
{ "model": "llama3.2", "stream": false, "messages": [ { "role": "user", "content": "Hi" } ] }
```

Objects `{ }`, arrays `[ ]`, strings, numbers, `true`/`false`, `null`.

## Serialising with `System.Text.Json`

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

var dto = new { Title = "Week 3", Pages = 12 };
string json = JsonSerializer.Serialize(dto);                 // {"Title":"Week 3","Pages":12}

record Note(string Title, int Pages);
var note = JsonSerializer.Deserialize<Note>("""{"Title":"Week 3","Pages":12}""");

// map JSON names to C# names explicitly
record ChatReply([property: JsonPropertyName("message")] Message Message);
record Message([property: JsonPropertyName("content")] string Content);
```

(Remember: in `Program.cs`, put the `record` lines after the statements.)

- **Anonymous objects** (`new { model = "...", stream = false }`) are handy request bodies. Property
  names are used as-is.
- `[JsonPropertyName("...")]` maps lower-case JSON to PascalCase C#. `[property: …]` puts the
  attribute on the record's property.
- Only the properties you declare are read. Extra JSON fields are ignored.

## `HttpClient`

```csharp
using System.Net.Http.Json;

var http = new HttpClient { BaseAddress = new Uri("http://localhost:11434"), Timeout = TimeSpan.FromMinutes(2) };

// GET JSON
var tags = await http.GetFromJsonAsync<JsonElement>("/api/tags");

// POST JSON, read JSON
var body = new
{
    model = "llama3.2",
    stream = false,
    messages = new[] { new { role = "user", content = "What is an embedding?" } }
};
using var response = await http.PostAsJsonAsync("/api/chat", body);
response.EnsureSuccessStatusCode();                       // throws HttpRequestException on 4xx/5xx
var reply = await response.Content.ReadFromJsonAsync<ChatReply>();
Console.WriteLine(reply?.Message.Content);
```

### Headers (API keys)

```csharp
using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions")
{
    Content = JsonContent.Create(body)
};
request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
using var res = await http.SendAsync(request);
```

## Don't `new HttpClient()` per call: use `IHttpClientFactory`

Creating and disposing an `HttpClient` for every request can exhaust sockets. Keeping one forever
ignores DNS changes. In ASP.NET Core, register **named** or **typed** clients and let the factory
manage connections:

```csharp
builder.Services.AddHttpClient("ai-chat", c => c.Timeout = TimeSpan.FromMinutes(5));

public class ChatProvider(IHttpClientFactory factory)
{
    public async Task<string> AskAsync(string question)
    {
        var client = factory.CreateClient("ai-chat");
        // ... build request, SendAsync, read JSON
        return "";
    }
}
```

:::tip[Where StudyApp uses this]
This is all an AI provider is. Compare with [Ollama providers, line by line](/doc/studyapp/latest/ai-providers/ollama/)
and [OpenAI-compatible providers](/doc/studyapp/latest/ai-providers/openai-compatible/). StudyApp's
[Lab 1](/doc/studyapp/latest/ai-fundamentals/lab-first-ai-calls/) is a good next exercise after this lesson.
:::

## Exercises

1. Call the free API `https://api.github.com/repos/dotnet/runtime` (add a `User-Agent` header:
   `http.DefaultRequestHeaders.UserAgent.ParseAdd("csharp-course")`) and print `stargazers_count`
   using a record with `[JsonPropertyName]`.
2. Serialise a `List<Note>` to JSON with indentation (`new JsonSerializerOptions { WriteIndented = true }`)
   and deserialise it back.
3. If you have Ollama: POST to `/api/chat` and print the model's answer. If not, POST to
   `https://httpbin.org/post` and print the echoed `json` field.

<details>
<summary>Solutions</summary>

```csharp
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

// 1
var http = new HttpClient();
http.DefaultRequestHeaders.UserAgent.ParseAdd("csharp-course");
var repo = await http.GetFromJsonAsync<Repo>("https://api.github.com/repos/dotnet/runtime");
Console.WriteLine(repo?.Stars);

// 2
var notes = new List<Note> { new("A", 1), new("B", 2) };
var json = JsonSerializer.Serialize(notes, new JsonSerializerOptions { WriteIndented = true });
Console.WriteLine(json);
var back = JsonSerializer.Deserialize<List<Note>>(json);
Console.WriteLine(back?.Count);

// 3 (httpbin)
using var res = await http.PostAsJsonAsync("https://httpbin.org/post", new { question = "hi" });
var echo = await res.Content.ReadFromJsonAsync<JsonElement>();
Console.WriteLine(echo.GetProperty("json"));

record Repo([property: JsonPropertyName("stargazers_count")] int Stars);
record Note(string Title, int Pages);
```

</details>
