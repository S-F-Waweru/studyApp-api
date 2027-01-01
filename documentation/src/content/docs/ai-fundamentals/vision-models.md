---
title: "Vision models & image captioning"
description: "How multimodal models read images, why StudyApp turns diagrams into text at indexing time, and the two wire formats for sending an image."
sidebar:
  order: 8
---

## The problem: knowledge locked in pictures

Study material is full of images: architecture diagrams, slide screenshots, scanned pages,
photos of a whiteboard. Text extraction sees none of it. A question like "what sits between
the ingress and the pods?" may only be answered by a diagram.

## Multimodal (vision) models

A **vision-language model** accepts images alongside text. Internally, an image encoder
turns the picture into a sequence of "image tokens" the language model attends to, just
like text tokens. You can then ask it to describe, transcribe or reason about the image.

Examples: `llava`, `llama3.2-vision`, `qwen2.5vl`, `gemma3` (Ollama); GPT-4o-class models
(OpenAI-compatible APIs).

## Caption at index time, not at question time

There are two ways to use vision in RAG:

| | Caption at indexing | Send images at question time |
|---|---|---|
| Cost | Once per image | Every question |
| Searchable? | **Yes.** The caption is embedded like any text | No. The image must be retrieved some other way first |
| Works with text-only chat models | Yes | No |

StudyApp **captions at indexing time**: each large image becomes a `Caption` block whose
text is a dense description, which is then chunked and embedded. A question about the
diagram now matches its caption by meaning.

The prompt is deliberately strict (`StudyApp.Infrastructure/Embeddings/ImageCaptioner.cs`):

```csharp
private const string Prompt =
    "You are preparing study material. Transcribe ALL text visible in this image, then describe " +
    "the diagram or figure: its components, labels, and the relationships between them. " +
    "Be factual and dense; do not speculate.";
```

"Transcribe ALL text" makes captioning double as **OCR** for screenshots. Scanned PDF pages are read by
[Tesseract](../../indexing/scanned-pages/) first.
"Do not speculate" reduces invented details that would later be cited as fact.

## Two wire formats for images

**Ollama** puts base64 images in an `images` array next to the text:

```json
{
  "model": "llama3.2-vision",
  "stream": false,
  "messages": [
    { "role": "user", "content": "Describe this diagram", "images": ["iVBORw0KGgo..."] }
  ]
}
```

**OpenAI-compatible** APIs use a *content array* with typed parts and a data URL:

```json
{
  "model": "gpt-4o-mini",
  "messages": [{
    "role": "user",
    "content": [
      { "type": "text", "text": "Describe this diagram" },
      { "type": "image_url", "image_url": { "url": "data:image/png;base64,iVBORw0KGgo..." } }
    ]
  }]
}
```

StudyApp implements both behind `IVisionProvider`
([Ollama provider](../../ai-providers/ollama/),
[OpenAI-compatible provider](../../ai-providers/openai-compatible/)).

## Practical rules StudyApp applies

- **Skip small images** (< 12,000 bytes). Icons and logos waste model time and pollute the
  index.
- **Best-effort.** If captioning fails or no vision model is configured, the document is
  still indexed. Only the image is skipped.
- **Fingerprint first.** Captioning is the most expensive step, so the worker skips the
  whole pipeline when the source fingerprint hasn't changed
  ([The worker](../../indexing/worker/)).
- **Vision falls back to the chat model** when no page reader is configured and the chat model runs in Ollama. This
  only works if the chat model is multimodal.

## Key takeaways

- Caption images **once**, at indexing, so diagrams become searchable text.
- Ask for transcription + structured description, and forbid speculation.
- Treat vision as best-effort enrichment, never a reason to fail indexing.
