---
title: "Image captioning"
description: "CaptionImagesAsync and ImageCaptioner line by line — size filtering, best-effort vision calls, and turning an Image block into a searchable Caption block that keeps its bytes."
sidebar:
  order: 6
---

## Where captioning runs

`TextExtractor.ExtractDocumentAsync` and `ExtractScribbleAsync` call `CaptionImagesAsync`
whenever the extraction produced at least one `Image` block. Image blocks come from:

- scanned or graphics-only **PDF pages** (`PdfTextExtractor`);
- standalone **image uploads** (`.png`, `.jpg`, `.webp`);
- **pasted images in Excalidraw** scenes.

## `TextExtractor.CaptionImagesAsync`

```csharp
private async Task<ExtractionResult> CaptionImagesAsync(ExtractionResult result, CancellationToken ct)
{
    var blocks = new List<ExtractedBlock>(result.Blocks.Count);

    foreach (var block in result.Blocks)
    {
        if (block.Kind != BlockKind.Image || block.ImageBytes is null) { blocks.Add(block); continue; }

        // skip icons/logos: real diagrams are large
        if (block.ImageBytes.Length < 12_000) { blocks.Add(block); continue; }

        var caption = await _captioner.CaptionAsync(block.ImageBytes, block.ImageContentType ?? "image/png", ct);
        if (caption is null) { blocks.Add(block); continue; } // best-effort: keep the raw image block

        // The caption keeps the bytes so the worker persists exactly one image per figure
        // and indexes the description as searchable text.
        blocks.Add(new ExtractedBlock(BlockKind.Caption, caption, block.HeadingPath, block.Locator,
                                      block.Order, block.ImageBytes, block.ImageContentType));
    }

    return result with { Blocks = blocks };
}
```

Step by step:

1. Build a **new** block list. Records are immutable, so blocks are replaced, not edited.
2. Non-image blocks pass through untouched.
3. **Images under 12,000 bytes are skipped.** Icons, bullets and logos are small. Diagrams
   and screenshots are not. This one check saves most of the vision calls in a typical deck
   or PDF.
4. Ask the captioner. `null` means no caption (no provider, failure, or empty reply), so the
   raw image block is kept. It has no text, so the chunker drops it and the image simply isn't
   searchable.
5. On success, the `Image` block becomes a **`Caption`** block with the same heading path,
   locator, order **and bytes**. The chunker emits captions as atomic chunks of kind
   `caption`, and the worker saves the bytes next to them (`ImagePath`).

## `ImageCaptioner`

`StudyApp.Infrastructure/Embeddings/ImageCaptioner.cs`

```csharp
public class ImageCaptioner : IImageCaptioner
{
    private const string Prompt =
        "You are preparing study material. Transcribe ALL text visible in this image, then describe " +
        "the diagram or figure: its components, labels, and the relationships between them. " +
        "Be factual and dense; do not speculate.";

    private readonly IAiSettingsRepository _settings;
    private readonly IEnumerable<IVisionProvider> _providers;
    private readonly IFileStorage _storage;           // injected but unused

    public async Task<string?> CaptionAsync(byte[] image, string contentType, CancellationToken ct = default)
    {
        var config = (await _settings.GetAsync()).ToVisionConfig();
        var provider = _providers.FirstOrDefault(p => p.ProviderType == config.Provider);
        if (provider is null) return null; // no vision model -> caller keeps the raw image

        try
        {
            var caption = await provider.DescribeAsync(config, image, contentType, Prompt, ct);
            return string.IsNullOrWhiteSpace(caption) ? null : caption;
        }
        catch (Exception)
        {
            return null; // captioning is best-effort; never fail the whole document for one image
        }
    }
}
```

| Line | Explanation |
|---|---|
| `ToVisionConfig()` | Vision settings, falling back to the chat model and URL ([Provider overview](../../ai-providers/overview/#the-config-records)) |
| `provider is null → null` | No provider matches the type, so skip captioning |
| `DescribeAsync(config, image, contentType, Prompt, ct)` | One vision call per image (Ollama `images` array or OpenAI `image_url`) |
| `IsNullOrWhiteSpace → null` | An empty reply is treated as no caption |
| `catch (Exception) → null` | **Every** failure (network, 404 model, 400 "model doesn't support images", timeout) is swallowed |

:::caution[Silent failures]
Swallowing every exception keeps indexing robust, but makes a misconfigured vision model
**invisible**: documents report `Indexed` and their diagrams simply aren't searchable.
Logging the exception at `Warning` (inject `ILogger<ImageCaptioner>`) would make the cause
easy to find in SigNoz.

Also: when no vision model is configured, captions go to the **chat** model. If that model
isn't multimodal, every caption fails (silently).
:::

## Cost model

For a 100-page scanned PDF with no text layer, every page becomes one or more images, so 100+
vision calls of several seconds each. That's why the worker checks the **fingerprint first**:
re-uploading or re-saving the same bytes costs zero vision calls.

Try it yourself in [Lab 6: an image captioner](../lab-vision-captioner/).
