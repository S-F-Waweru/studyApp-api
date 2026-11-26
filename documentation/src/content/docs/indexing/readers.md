---
title: "Format readers"
description: "How PDF, Word, PowerPoint, Excel, Markdown and Excalidraw scenes are turned into structured blocks — heading detection, heading stacks, locators — function by function."
sidebar:
  order: 5
---

All readers live in `StudyApp.Infrastructure/Embeddings/Readers/`. They are **pure**: bytes or
text in, `ExtractionResult` out, with no database, network or AI. That makes them easy to test
and safe to register as singletons.

## The heading-stack pattern

Every structured reader keeps a **heading stack** to compute breadcrumbs like
`Kubernetes > Networking > Services`:

```csharp
headingStack.RemoveAll(h => h.Level >= level);  // pop siblings and deeper levels
headingStack.Add((level, text));                // push the new heading
// breadcrumb of the last 3 levels:
string.Join(" > ", stack.TakeLast(3).Select(h => h.Text));
```

Example with Markdown:

| Line | Stack after | Breadcrumb for following text |
|---|---|---|
| `# Kubernetes` | [(1, Kubernetes)] | Kubernetes |
| `## Networking` | [(1, Kubernetes), (2, Networking)] | Kubernetes > Networking |
| `### Services` | [… , (3, Services)] | Kubernetes > Networking > Services |
| `## Storage` | [(1, Kubernetes), (2, Storage)] | Kubernetes > Storage |

`TakeLast(3)` caps very deep outlines, keeping the most specific levels.

## `PdfTextExtractor` (PdfPig)

PDFs have **no semantic structure**: just positioned glyphs with font sizes. The reader infers
structure in two passes.

### Pass 1: the median font size

```csharp
using var pdf = PdfDocument.Open(bytes);
// ...
var sizes = new List<double>();
foreach (var page in pdf.GetPages())
    foreach (var word in page.GetWords(NearestNeighbourWordExtractor.Instance))
        if (word.Letters.Count > 0) sizes.Add(word.Letters[0].FontSize);

var medianSize = sizes.Count == 0 ? 0 : sizes.OrderBy(s => s).ElementAt(sizes.Count / 2);
```

The **median** word font size is the body text size. The median, not the mean, so a few huge
titles don't skew it. `NearestNeighbourWordExtractor` groups letters into words by proximity,
which is more robust than splitting on spaces for PDFs.

### Pass 2: lines, headings and scanned pages

```csharp
foreach (var page in pdf.GetPages())
{
    var locator = $"p.{page.Number}";
    var words = page.GetWords(NearestNeighbourWordExtractor.Instance).ToList();

    if (words.Count == 0)
    {
        // scanned page or pure diagram — hand it to the vision stage
        foreach (var image in page.GetImages())
            if (image.TryGetPng(out var png))
                blocks.Add(new ExtractedBlock(BlockKind.Image, null, Current(headingStack), locator, order++, png, "image/png"));
        continue;
    }
```

- **Every block gets `p.N`** as its locator, which is what makes "page 42" citations possible.
- **A page with no words** is either scanned or pure graphics. Its images are converted to PNG
  and become `Image` blocks for captioning (which also transcribes text: OCR via vision).
  Images on pages that **do** have text are ignored, so embedded diagrams in normal pages
  aren't captioned.

```csharp
    var lines = words
        .GroupBy(w => Math.Round(w.BoundingBox.Bottom, 0))
        .OrderByDescending(g => g.Key)
        .Select(g => new
        {
            Text = string.Join(" ", g.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text)),
            Size = g.SelectMany(w => w.Letters).Select(l => l.FontSize).DefaultIfEmpty(medianSize).Average(),
            Left = g.Min(w => w.BoundingBox.Left),
            Right = g.Max(w => w.BoundingBox.Right)
        });
```

Words are grouped into **lines** by their rounded baseline (`Bottom`). PDF coordinates start at
the **bottom** of the page, so `OrderByDescending` reads top to bottom. Within a line, words are
ordered left to right. Each line gets its average font size.

```csharp
    foreach (var line in lines)
    {
        var text = line.Text.Trim();
        if (text.Length == 0) continue;

        var isHeading = medianSize > 0 && line.Size > medianSize * 1.15 && text.Length < 120;
        if (isHeading)
        {
            headingStack.RemoveAll(h => h.Size >= line.Size);
            headingStack.Add((line.Size, text));
            blocks.Add(new ExtractedBlock(BlockKind.Heading, text, Current(headingStack), locator, order++));
        }
        else
            blocks.Add(new ExtractedBlock(BlockKind.Text, text, Current(headingStack), locator, order++));
    }
}
return new ExtractionResult(blocks, PageCount: pdf.NumberOfPages);
```

**Heading heuristic:** a line at least **15% larger** than body text and shorter than 120
characters. The heading stack uses **font size as level**: a bigger heading pops smaller ones.

Limitations to know: two-column layouts interleave lines from both columns (same baseline),
tables become plain lines, and bold-but-same-size headings aren't detected.

## `OpenXmlTextExtractor`: Word

```csharp
using var doc = WordprocessingDocument.Open(stream, false);
var body = doc.MainDocumentPart?.Document?.Body;
if (body is null) return ExtractionResult.Failed("Document body is empty.");

foreach (var element in body.Elements())
{
    switch (element)
    {
        case Paragraph p when !string.IsNullOrWhiteSpace(p.InnerText):
            var style = p.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
            var level = style is not null && style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(style.Replace("Heading", "").Trim(), out var l) ? l : 0;
            // level > 0 → Heading block (update stack), else Text block
            break;

        case Table table:
            var rows = table.Elements<TableRow>().Select(r =>
                string.Join(" | ", r.Elements<TableCell>().Select(c => c.InnerText.Trim())));
            blocks.Add(new ExtractedBlock(BlockKind.Table, string.Join("\n", rows), Current(headingStack), null, order++));
            break;
    }
}
```

- Word **does** have semantic structure: paragraph styles `Heading1`, `Heading2`, …. The level
  is parsed from the style id.
- `case Paragraph p when ...` is a **type pattern with a guard** in a `switch` statement.
- Tables become pipe-separated rows (`cell | cell | cell`), a compact form that LLMs read well,
  emitted as an atomic `Table` block.
- **No locator**: Word has no fixed pages until it's rendered.
- Only top-level body elements are read. Text in headers, footers, text boxes and nested
  tables is skipped, and so are images inside Word files.

## `OpenXmlTextExtractor`: PowerPoint

```csharp
var slides = (doc.PresentationPart?.SlideParts ?? [])
    .Select((s, i) => (Root: s.Slide, Index: i + 1))
    .ToList();

foreach (var (root, index) in slides)
{
    var title = root.Descendants<P.TextBody>()
        .SelectMany(t => t.Descendants<A.Paragraph>())
        .Select(p => string.Concat(p.Descendants<A.Text>().Select(t => t.Text)))
        .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)) ?? $"Slide {index}";

    blocks.Add(new ExtractedBlock(BlockKind.Heading, title, null, $"slide {index}", order++));

    var body = string.Join("\n", /* every other non-empty paragraph */ ...);
    if (!string.IsNullOrWhiteSpace(body))
        blocks.Add(new ExtractedBlock(BlockKind.Text, body, title, $"slide {index}", order++));
}
return new ExtractionResult(blocks, PageCount: slides.Count);
```

- **The slide title is the first non-empty paragraph**, and every slide is a heading boundary,
  so slides never merge into one chunk.
- Locator `slide N`, `PageCount` = number of slides.

:::note[Slide order]
`SlideParts` enumerates parts in package order, which usually but not always matches the
presentation order (that's defined by `PresentationPart.Presentation.SlideIdList`). A
reordered deck can get wrong slide numbers.
:::

## `SpreadsheetTextExtractor` (ClosedXML)

```csharp
using var workbook = new XLWorkbook(stream);
foreach (var sheet in workbook.Worksheets)
{
    var rows = sheet.RowsUsed().Select(r =>
        string.Join(" | ", r.CellsUsed().Select(c => c.GetFormattedString().Trim())));

    var text = string.Join("\n", rows);
    if (string.IsNullOrWhiteSpace(text)) continue;

    blocks.Add(new ExtractedBlock(BlockKind.Table, text, sheet.Name, $"sheet:{sheet.Name}", order++));
}
return new ExtractionResult(blocks, PageCount: workbook.Worksheets.Count);
```

One **`Table` block per sheet**, with the sheet name as heading and locator. `GetFormattedString()`
returns what the user sees (`"12.5%"`, `"2026-01-31"`), not the raw value.

:::caution[Big sheets become one huge chunk]
Table blocks are **atomic**: never split. A 5,000-row sheet becomes one chunk of maybe 100k
tokens. That exceeds the embedding model's input limit (`nomic-embed-text`: 8,192 tokens,
and Ollama may truncate even earlier), and it's then too large for the retrieval budget. In
`RetrievalService` it's admitted only as the *first* item, consuming the entire
budget. Splitting tables into row groups (repeating the header row in each) is the standard fix.
:::

## `MarkdownTextExtractor` (Markdig)

```csharp
var document = Markdown.Parse(markdown);
foreach (var block in document)
{
    if (block is HeadingBlock heading)
    {
        var text = heading.Inline?.FirstChild?.ToString() ?? string.Empty;
        // heading stack by heading.Level ...
    }
    else if (block is FencedCodeBlock code)
        blocks.Add(new ExtractedBlock(BlockKind.Code, code.Lines.ToString(), Current(headingStack), null, order++));
    else if (block is ParagraphBlock paragraph)
    {
        var text = paragraph.Inline?.FirstChild?.ToString();
        // ... Text block
    }
}
```

Markdig parses Markdown into an AST. Headings drive the stack, fenced code becomes atomic `Code`
blocks, and paragraphs become `Text`.

:::caution[Bug: only the first inline is read]
`paragraph.Inline?.FirstChild?.ToString()` returns only the **first inline element** of a
paragraph. For `"Pods are **ephemeral** and restart often."` the inlines are
`Literal("Pods are ")`, `Emphasis(...)`, `Literal(" and restart often.")`, so only
`"Pods are "` is indexed. A paragraph that wraps over several source lines is split by
`LineBreakInline`s too, so **only its first line** survives. The same applies to headings with
formatting or links. Anything after the first bold word, link, inline code or line break is
silently dropped. The usual fix is to concatenate
all inline descendants (or render the paragraph to plain text with
`Markdown.ToPlainText`).

Also: only **top-level** blocks are visited. Lists (`ListBlock`), block quotes (`QuoteBlock`),
tables and indented code are skipped entirely, and they're common in study notes.
:::

## `ScribbleCanvasExtractor`: Excalidraw scenes

An Excalidraw scene is JSON:

```json
{
  "elements": [
    { "id": "f1", "type": "frame", "name": "Networking" },
    { "id": "t1", "type": "text", "text": "Service → Pods", "frameId": "f1" },
    { "id": "i1", "type": "image", "fileId": "abc", "frameId": "f1" },
    { "id": "x", "type": "rectangle", "isDeleted": true }
  ],
  "files": { "abc": { "dataURL": "data:image/png;base64,iVBOR..." } }
}
```

```csharp
public (ExtractionResult Result, List<ScribbleImage> Images) Extract(string title, string canvasJson)
{
    blocks.Add(new ExtractedBlock(BlockKind.Heading, title, null, null, order++));

    JsonDocument doc;
    try { doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(canvasJson) ? "{}" : canvasJson); }
    catch (JsonException) { return (ExtractionResult.Failed("Scribble canvas data is not valid JSON."), images); }

    using (doc)
    {
        var frames = ReadFrames(doc.RootElement);           // id → frame name, first
        foreach (var element in elements.EnumerateArray())
        {
            if (isDeleted) continue;                         // deleted elements must never be indexed
            var heading = FrameOf(element, frames);          // frame name as breadcrumb + locator
            if (type == "text")  blocks.Add(Text block (value.Trim(), heading, heading));
            if (type == "image") { images.Add(ReadImage(...)); blocks.Add(Image block); }
        }
    }
    return (new ExtractionResult(blocks, SuggestedTitle: title), images);
}
```

- **Returns a tuple** `(Result, Images)`: named tuple elements in the return type.
- `JsonDocument` is a read-only, pooled JSON DOM. It must be disposed (`using (doc)`).
- **Frames are read first**, so a text element can resolve a frame declared later in the array.
  Frames act like headings: text in frame "Networking" gets `HeadingPath = Locator = "Networking"`.
- **Deleted elements are skipped.** Excalidraw keeps deleted elements in the scene with
  `isDeleted: true` (for undo and collaboration), and indexing them would let chat cite
  text the user erased.
- Shapes (rectangles, arrows) carry no text and are ignored. Text bound to a shape is its own
  `text` element, so it's still captured.

`ReadImage` decodes the `files` map:

```csharp
var comma = dataUrl.IndexOf(',');
var header = dataUrl[..comma];                 // "data:image/png;base64"
var payload = dataUrl[(comma + 1)..];
var contentType = header.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
    ? header[5..].Split(';')[0]                // "image/png"
    : "image/png";
try { return new ScribbleImage(Convert.FromBase64String(payload), contentType, frameName); }
catch (FormatException) { return null; }
```

A data URL is `data:<mime>;base64,<payload>`. Ranges split it without allocating intermediate
arrays of parts.
