---
title: "Lab 6 — An image captioner for search"
description: "Standalone lab: a console tool that sends images to a vision model (Ollama or OpenAI-compatible), applies StudyApp's size filter and prompt, and makes diagrams searchable by embedding the captions."
sidebar:
  order: 10
  label: "Lab 6 · Vision captioner"
---

**Goal:** point a console app at a folder of images (screenshots, diagrams, photos of notes).
It captions each large image with a vision model, embeds the captions, and lets you search the
images by meaning.

**Time:** 30–45 minutes. **Needs:** Ollama with a vision model and `nomic-embed-text`.

```bash
ollama pull llama3.2-vision      # or qwen2.5vl, gemma3, llava
ollama pull nomic-embed-text
mkdir ai-lab6 && cd ai-lab6 && dotnet new console
mkdir images   # drop a few .png/.jpg diagrams and screenshots here
```

## The program

`Program.cs`:

```csharp
using System.Net.Http.Json;
using System.Text.Json.Serialization;

const string VisionModel = "llama3.2-vision";
const string EmbedModel = "nomic-embed-text";
const int MinBytes = 12_000; // StudyApp's icon/logo filter

const string CaptionPrompt =
    "You are preparing study material. Transcribe ALL text visible in this image, then describe " +
    "the diagram or figure: its components, labels, and the relationships between them. " +
    "Be factual and dense; do not speculate.";

var http = new HttpClient { BaseAddress = new Uri("http://localhost:11434"), Timeout = TimeSpan.FromMinutes(5) };
var index = new List<(string File, string Caption, float[] Vector)>();

foreach (var path in Directory.EnumerateFiles("images"))
{
    var bytes = await File.ReadAllBytesAsync(path);
    if (bytes.Length < MinBytes) { Console.WriteLine($"skip (small)  {path}"); continue; }

    string? caption;
    try { caption = await CaptionAsync(bytes); }
    catch (Exception ex) { Console.WriteLine($"skip (vision failed: {ex.Message})  {path}"); continue; } // best-effort

    if (string.IsNullOrWhiteSpace(caption)) continue;

    index.Add((path, caption, await EmbedAsync(caption)));
    Console.WriteLine($"\n== {path}\n{caption}\n");
}

while (true)
{
    Console.Write("\nsearch> ");
    var query = Console.ReadLine();
    if (string.IsNullOrWhiteSpace(query)) break;

    var q = await EmbedAsync(query);
    foreach (var hit in index.Select(i => (i.File, Score: Cosine(q, i.Vector))).OrderByDescending(h => h.Score).Take(3))
        Console.WriteLine($"{hit.Score:F3}  {hit.File}");
}

async Task<string?> CaptionAsync(byte[] image)
{
    var body = new
    {
        model = VisionModel,
        stream = false,
        messages = new[] { new { role = "user", content = CaptionPrompt, images = new[] { Convert.ToBase64String(image) } } }
    };
    using var response = await http.PostAsJsonAsync("/api/chat", body);
    response.EnsureSuccessStatusCode();
    return (await response.Content.ReadFromJsonAsync<ChatResponse>())?.Message.Content;
}

async Task<float[]> EmbedAsync(string text)
{
    using var response = await http.PostAsJsonAsync("/api/embeddings", new { model = EmbedModel, prompt = text });
    response.EnsureSuccessStatusCode();
    return (await response.Content.ReadFromJsonAsync<EmbeddingResponse>())!.Embedding;
}

static double Cosine(float[] a, float[] b)
{
    double dot = 0, na = 0, nb = 0;
    for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
    return dot / (Math.Sqrt(na) * Math.Sqrt(nb));
}

record ChatResponse([property: JsonPropertyName("message")] Msg Message);
record Msg([property: JsonPropertyName("content")] string Content);
record EmbeddingResponse([property: JsonPropertyName("embedding")] float[] Embedding);
```

Run `dotnet run`, then search for things like "load balancer in front of pods" or
"sequence diagram for login". The matching screenshot comes up even though you never typed
its file name, because its *caption* matched.

## Switch to an OpenAI-compatible vision model

Replace `CaptionAsync`'s body with the content-array format (and point `http` at the provider
with an `Authorization: Bearer` header):

```csharp
var dataUrl = $"data:image/png;base64,{Convert.ToBase64String(image)}";
var body = new
{
    model = "gpt-4o-mini",
    messages = new[]
    {
        new
        {
            role = "user",
            content = new object[]
            {
                new { type = "text", text = CaptionPrompt },
                new { type = "image_url", image_url = new { url = dataUrl } }
            }
        }
    }
};
// POST /v1/chat/completions → choices[0].message.content
```

## Experiments

1. **Prompt matters.** Remove "Transcribe ALL text" and search for a word that appears only
   *inside* an image. Recall drops sharply.
2. **Size filter.** Lower `MinBytes` to 0 and add an icon. Note the wasted vision call and the
   junk caption that now matches random queries.
3. **Speculation.** Remove "do not speculate" and compare captions of an ambiguous sketch.
   Invented details appear, which would later be cited as fact.

## How StudyApp does it

| Lab | StudyApp |
|---|---|
| Folder of images | Images inside PDFs (scanned pages), uploads, Excalidraw pastes |
| `try/catch` → skip | `ImageCaptioner` returns `null` → image block kept, not searchable |
| Caption embedded alone | Caption becomes a `Caption` block → atomic chunk with heading path and locator, image bytes saved to `files/images/...` |
| Fixed model | `AiSettings.Vision*`, falling back to the chat model |
