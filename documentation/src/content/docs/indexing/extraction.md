---
title: "Extraction: TextExtractor & file detection"
description: "The ExtractedBlock model, TextExtractor's fingerprinting and per-source extraction, magic-byte file type detection, and how image blocks are routed to captioning."
sidebar:
  order: 4
---

## The intermediate format: `ExtractedBlock`

Every source, whether a note, a PDF, a slide deck or an Excalidraw canvas, is converted into
**one common format** before chunking. This is the key design move: the chunker and the
worker never need to know about PDFs or Excalidraw.

`StudyApp.Application/Embeddings/ExtractionResult.cs`

```csharp
public enum BlockKind { Text, Heading, Table, Code, Image, Caption }

public record ExtractedBlock(
     BlockKind Kind,
     string? Text,
     string? HeadingPath,   // "Kubernetes > Networking"
     string? Locator,       // "p.42" | "sheet:Overview" | "frame:Networking"
     int Order,
     byte[]? ImageBytes = null,
     string? ImageContentType = null
);

public record ExtractionResult(
     IReadOnlyList<ExtractedBlock> Blocks,
     int? PageCount = null,
     string? FailureReason = null,
     string? SuggestedTitle = null)
{
     public static ExtractionResult Failed(string reason) => new(Array.Empty<ExtractedBlock>(), FailureReason: reason);

     // Nothing worth chunking: no block carries text or image bytes.
     public bool IsEmpty => Blocks.Count == 0 ||
                            Blocks.All(b => string.IsNullOrWhiteSpace(b.Text) && b.ImageBytes is not { Length: > 0 });
}
```

| Field | Meaning |
|---|---|
| `Kind` | What the block is. Decides how the chunker treats it (headings set context; tables, code, images and captions are atomic) |
| `Text` | The content. `null` for an image block that hasn't been captioned |
| `HeadingPath` | Breadcrumb of the enclosing headings (max 3 levels in most readers) |
| `Locator` | Where it is in the original: page, slide, sheet, frame |
| `Order` | Reading order, which the chunker sorts by |
| `ImageBytes`, `ImageContentType` | Raw image for `Image`/`Caption` blocks |

`ExtractionResult.Failed(...)` is a **static factory** for the failure case, which makes
"unsupported file" an ordinary return value rather than an exception.

## The extractor interface

```csharp
// StudyApp.Application/Embeddings/ITextExtractor.cs
public interface ITextExtractor
{
    Task<ExtractionResult> ExtractAsync(string sourceType, Guid sourceId, CancellationToken ct = default);

    // Cheap: hash of the raw source only. Lets the worker skip expensive work
    // (vision captions, re-embedding) when nothing actually changed.
    Task<string> FingerprintAsync(string sourceType, Guid sourceId, CancellationToken ct = default);
}
```

## `TextExtractor`

`StudyApp.Infrastructure/Embeddings/TextExtractor.cs`. It depends on `AppDbContext` (to load
rows), `IFileStorage` (to read uploads), the five format readers and `IImageCaptioner`.

### `FingerprintAsync`

```csharp
public async Task<string> FingerprintAsync(string sourceType, Guid sourceId, CancellationToken ct = default)
{
    switch (sourceType)
    {
        case "document":
            var doc = await _context.Documents.FindAsync([sourceId], ct);
            return doc is null ? "" : await HashStreamAsync(doc.StoragePath);

        case "scribble":
            var scribble = await _context.Scribbles.FindAsync([sourceId], ct);
            if (scribble is null) return "";

            // Hash the *extracted* content, never the raw scene: dragging a shape must not
            // trigger re-embedding, but editing text or pasting an image must.
            var (canvasResult, canvasImages) = _canvas.Extract(scribble.Title, scribble.CanvasData);
            var canvasText = string.Join("\n", canvasResult.Blocks.Select(b => $"{b.Kind}|{b.HeadingPath}|{b.Text}"));
            var canvasMedia = string.Join(",", canvasImages.Select(i => i.Bytes.Length));

            return HashString($"{scribble.Title}\u0000{canvasText}\u0000{canvasMedia}");

        case "note":
            var note = await _context.Notes.FindAsync([sourceId], ct);
            return note is null ? "" : HashString(note.Title + "\u0000" + note.Content);

        default: return "";
    }
}
```

- **Documents:** hash the file bytes as a stream (`SHA256.HashDataAsync(stream)`), without
  loading the whole file into memory.
- **Scribbles:** the clever one. Excalidraw's scene JSON changes on *every* interaction
  (positions, zoom, selection). Hashing the raw JSON would re-index on each autosave. Instead
  it runs the **cheap** canvas extraction (pure JSON parsing, no AI) and hashes only what would
  be indexed: kind, frame and text of each block, plus image byte lengths.
- `\u0000` (NUL) separators stop field boundaries from blurring
  (`"ab" + "c"` vs `"a" + "bc"`).
- `""` means "can't fingerprint", and `IsCurrentAsync` treats an empty fingerprint as "not
  current".

:::note[Image sizes, not image hashes]
`canvasMedia` uses image **byte lengths**. Replacing a pasted screenshot with a different one
of exactly the same size wouldn't be detected. Unlikely, but hashing the bytes would be exact,
at the cost of reading them.
:::

### `ExtractAsync`: dispatch by source type

```csharp
public async Task<ExtractionResult> ExtractAsync(string sourceType, Guid sourceId, CancellationToken ct = default) =>
    sourceType switch
    {
        "note" => await ExtractNoteAsync(sourceId, ct),
        "scribble" => await ExtractScribbleAsync(sourceId, ct),
        "document" => await ExtractDocumentAsync(sourceId, ct),
        _ => ExtractionResult.Failed($"Unsupported source type '{sourceType}'.")
    };
```

### Notes

```csharp
private async Task<ExtractionResult> ExtractNoteAsync(Guid sourceId, CancellationToken ct)
{
    var note = await _context.Notes.FindAsync([sourceId], ct);
    if (note is null) return ExtractionResult.Failed("Note not found.");

    var blocks = new List<ExtractedBlock>
    {
        new(BlockKind.Heading, note.Title, null, null, 0),
        new(BlockKind.Text, note.Content, note.Title, null, 1)
    };
    return new ExtractionResult(blocks, SuggestedTitle: note.Title);
}
```

A note becomes **one heading + one text block** whose heading path is the note title. The
Markdown content is *not* parsed into sections (unlike uploaded `.md` files). A long note is
packed and split by sentences only.

:::tip[Easy upgrade]
Notes are Markdown. Feeding `note.Content` through `MarkdownTextExtractor` (prefixing the title)
would give notes the same heading-aware chunks as uploaded Markdown files. Bump the pipeline
version if you do.
:::

### Documents

```csharp
private async Task<ExtractionResult> ExtractDocumentAsync(Guid sourceId, CancellationToken ct)
{
    var doc = await _context.Documents.FindAsync([sourceId], ct);
    if (doc is null) return ExtractionResult.Failed("Document not found.");

    await using var stream = await _storage.OpenReadAsync(doc.StoragePath);
    using var ms = new MemoryStream();
    await stream.CopyToAsync(ms, ct);
    var bytes = ms.ToArray();

    var type = FileTypeDetector.Detect(bytes.AsSpan(0, Math.Min(64, bytes.Length)), doc.Filename);
```

1. Load the row, open the file from storage, and copy it **fully into memory** (`ToArray()`).
   Every reader works on bytes or a `MemoryStream`. Simple, but a 500 MB upload means a 500 MB
   allocation (there's no upload size limit today).
2. Detect the type from the **first 64 bytes** plus the file name.

```csharp
    var result = type switch
    {
        DetectedFileType.Pdf => _pdf.Extract(bytes),
        DetectedFileType.Docx => _openXml.ExtractDocx(new MemoryStream(bytes)),
        DetectedFileType.Pptx => _openXml.ExtractPptx(new MemoryStream(bytes)),
        DetectedFileType.Xlsx => _spreadsheet.Extract(new MemoryStream(bytes)),
        DetectedFileType.Markdown => _markdown.Extract(System.Text.Encoding.UTF8.GetString(bytes)),
        DetectedFileType.PlainText => new ExtractionResult(new List<ExtractedBlock>
        {
            new(BlockKind.Text, System.Text.Encoding.UTF8.GetString(bytes), null, null, 0)
        }),
        DetectedFileType.Image => new ExtractionResult(new List<ExtractedBlock>
        {
            new(BlockKind.Image, null, null, "p.1", 0, bytes, "image/png")
        }),
        _ => ExtractionResult.Failed($"Unsupported file type for '{doc.Filename}'.")
    };

    if (result.FailureReason is null)
        result = result with { SuggestedTitle = doc.Filename };

    if (result.Blocks.Any(b => b.Kind == BlockKind.Image))
        result = await CaptionImagesAsync(result, ct);

    return result;
}
```

- Each format goes to its reader ([Format readers](../readers/)).
- Plain text becomes one big text block, which the chunker splits by sentences.
- A standalone **image upload** becomes one image block. It's always labelled `image/png`, even
  for a JPEG. Ollama ignores the type, but the OpenAI-compatible vision provider builds a data
  URL from it (`data:image/png;base64,<jpeg bytes>`), which most APIs tolerate.
- `result with { SuggestedTitle = doc.Filename }` uses non-destructive mutation of the record.
- Image blocks go through **captioning** before returning.

:::caution[Reader exceptions]
A corrupt PDF or DOCX makes PdfPig or OpenXml **throw**. That exception isn't converted to
`ExtractionResult.Failed`, so it escapes to the worker's outer `catch` and the document stays
`Extracting`. A `try/catch` around the `switch` returning `Failed(ex.Message)` would surface it
in the UI instead.
:::

### Scribbles

```csharp
private async Task<ExtractionResult> ExtractScribbleAsync(Guid sourceId, CancellationToken ct)
{
    var scribble = await _context.Scribbles.FindAsync([sourceId], ct);
    if (scribble is null) return ExtractionResult.Failed("Scribble not found.");

    // Typed canvas text is read straight out of the Excalidraw scene — no OCR needed for it.
    var (result, images) = _canvas.Extract(scribble.Title, scribble.CanvasData);
    if (result.FailureReason is not null) return result;

    // Pasted screenshots become image blocks so they go through the same caption path as documents.
    var blocks = result.Blocks
        .Concat(images.Select((img, i) => new ExtractedBlock(
            BlockKind.Image, null, img.FrameName, img.FrameName, result.Blocks.Count + i,
            img.Bytes, img.ContentType)))
        .ToList();

    var enriched = result with { Blocks = blocks };
    return images.Count > 0 ? await CaptionImagesAsync(enriched, ct) : enriched;
}
```

:::caution[Images are added twice]
`ScribbleCanvasExtractor.Extract` **already** adds an `Image` block for each image element *and*
returns the same image in the `images` list. This method then appends a second `Image` block
per image, so each pasted screenshot is **captioned twice** (two vision calls). The duplicate
captions are usually different strings, so the chunk dedupe doesn't catch them, and two near-identical
caption chunks get stored. Removing the `.Concat(...)` (or not adding blocks inside the canvas
extractor) fixes it.
:::

## `FileTypeDetector`: magic bytes first

`StudyApp.Infrastructure/Embeddings/FileTypeDetector.cs`

```csharp
public static DetectedFileType Detect(ReadOnlySpan<byte> head, string filename)
{
    if (head.Length >= 5 && head[..5].SequenceEqual("%PDF-"u8)) return DetectedFileType.Pdf;

    // ZIP magic — need the inner entry to distinguish Office formats
    if (head.Length >= 4 && head[0] == 0x50 && head[1] == 0x4B && head[2] == 0x03 && head[3] == 0x04)
        return ByExtension(filename);

    if (head.Length >= 8 && head[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
        return DetectedFileType.Image; // PNG
    if (head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
        return DetectedFileType.Image; // JPEG

    return ByExtension(filename);
}
```

**Magic bytes** are fixed signatures at the start of a file format. Detecting by content means
a PDF renamed to `.txt` is still read as a PDF.

| Signature | Format |
|---|---|
| `%PDF-` | PDF |
| `50 4B 03 04` (`PK..`) | ZIP container: DOCX, PPTX and XLSX are all ZIPs, so the extension decides |
| `89 50 4E 47 0D 0A 1A 0A` | PNG |
| `FF D8 FF` | JPEG |

`ByExtension` maps `.docx/.pptx/.xlsx/.md/.txt/.csv/.json/.cs/.ts/.sql/.png/.jpg/.webp`, and
anything else is `Unknown` → `Failed("Unsupported file type…")`.

:::note[C# note: spans]
`ReadOnlySpan<byte>` is a view over memory with no copy. `head[..5]` slices it,
`"%PDF-"u8` is a compile-time UTF-8 byte span, and `SequenceEqual` compares them
vectorised. That's the idiomatic way to do binary sniffing in modern .NET.
:::

## `CaptionImagesAsync`

Covered in [Image captioning](../image-captioning/).
