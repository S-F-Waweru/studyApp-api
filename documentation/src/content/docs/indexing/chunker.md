---
title: "The chunker, line by line"
description: "DocumentChunker in full — the buffer-and-flush loop, atomic blocks, heading boundaries, sentence splitting with overlap, embed text, and whitespace-normalised content hashes."
sidebar:
  order: 7
---

`StudyApp.Infrastructure/Embeddings/DocumentChunker.cs`. Theory first:
[Chunking](../../ai-fundamentals/chunking/).

## Output type: `ChunkSpec`

```csharp
public record ChunkSpec(
    string Text,             // the chunk body
    string EmbedText,        // heading breadcrumb + body (stored as ChunkText)
    string? HeadingPath,
    string? Locator,
    string Kind,             // "text" | "table" | "code" | "image" | "caption"
    string ContentHash,      // SHA-256 of whitespace-normalised Text
    string? SourceTitle,     // always null here; the worker falls back to SuggestedTitle
    byte[]? ImageBytes = null,
    string? ImageContentType = null);

public interface IDocumentChunker
{
    IReadOnlyList<ChunkSpec> Chunk(IReadOnlyList<ExtractedBlock> blocks);
}
```

A *spec* is a chunk without an embedding yet. The chunker is a **pure function**: no I/O, no
async, fully deterministic, which is ideal for unit tests.

## Constants

```csharp
private const int TargetTokens = 500;      // ~2000 chars, well inside the embedding model's 2K context
private const double OverlapRatio = 0.12;  // sentence-level overlap between sibling chunks
```

`OverlapRatio` is declared but **unused**. The actual overlap is "the last sentence"
(see `SplitBySentences`).

## `Chunk`: the main loop

```csharp
public IReadOnlyList<ChunkSpec> Chunk(IReadOnlyList<ExtractedBlock> blocks)
{
    var output = new List<ChunkSpec>();
    var buffer = new List<ExtractedBlock>();

    void Flush()
    {
        if (buffer.Count == 0) return;
        output.AddRange(PackBlocks(buffer));
        buffer.Clear();
    }
```

- `output` collects finished specs. `buffer` collects consecutive text blocks that may be
  packed into one chunk.
- `Flush()` is a **local function**: it closes over `output` and `buffer` and turns the buffer
  into one or more specs.

```csharp
    foreach (var block in blocks.OrderBy(b => b.Order))
    {
        // Headings never consume a chunk on their own — they set context for what follows.
        if (block.Kind == BlockKind.Heading) { Flush(); continue; }
```

**Rule 1: headings are boundaries, not content.** A heading ends the current chunk. Its text
survives as the `HeadingPath` of the blocks that follow (the readers already computed it).

```csharp
        // Atomic blocks: emit whole, never merged, never split.
        if (block.Kind is BlockKind.Table or BlockKind.Code or BlockKind.Image or BlockKind.Caption)
        {
            Flush();
            if (!string.IsNullOrWhiteSpace(block.Text))
                output.Add(MakeSpec(block, block.Text!, block.Kind.ToString().ToLowerInvariant()));
            continue;
        }
```

**Rule 2: tables, code, images and captions are atomic.** Half a table or half a function is
worse than useless. They flush the text before them and become exactly one chunk each. An
`Image` block without text (uncaptioned) is dropped by the `IsNullOrWhiteSpace` check.

```csharp
        // A heading change is a natural chunk boundary.
        if (buffer.Count > 0 && buffer[^1].HeadingPath != block.HeadingPath) Flush();

        buffer.Add(block);
        if (buffer.Sum(b => ExtractionPipeline.EstimateTokens(b.Text ?? "")) >= TargetTokens) Flush();
    }

    Flush();
    return output;
}
```

**Rule 3: a changed heading path flushes**, even without a heading block in between (e.g. a
new PDF page under a different section).

**Rule 4: pack up to the target.** Text blocks accumulate until their estimated tokens reach
500, then flush. The final `Flush()` emits whatever remains.

:::note[Performance detail]
`buffer.Sum(...)` re-estimates the whole buffer on every block, which is O(n²) in blocks per
chunk. With PDF lines as blocks (~20–40 per chunk) it's negligible. A running counter would
make it O(n).
:::

## `PackBlocks`: buffer → specs

```csharp
private IEnumerable<ChunkSpec> PackBlocks(List<ExtractedBlock> blocks)
{
    var text = string.Join("\n\n", blocks.Select(b => b.Text!.Trim()));
    var heading = blocks[0].HeadingPath;
    var locator = blocks[0].Locator;

    // Split on sentence boundaries if a single packed run overshot.
    foreach (var part in SplitBySentences(text, TargetTokens))
        yield return MakeSpec(blocks[0], part, "text", heading, locator);
}
```

- Blocks are joined with blank lines (paragraph breaks preserved).
- The chunk takes the heading and locator of its **first** block. A chunk spanning pages 12–13
  is cited as `p.12`.
- `yield return` makes this an **iterator**: specs are produced lazily as `AddRange` consumes them.

Why can a packed run exceed the target? Rule 4 checks *after* adding a block, so one large
block (a whole note, a long paragraph) can overshoot by a lot. `SplitBySentences` handles that.

## `SplitBySentences`: split with one-sentence overlap

```csharp
private static IEnumerable<string> SplitBySentences(string text, int targetTokens)
{
    if (ExtractionPipeline.EstimateTokens(text) <= targetTokens) { yield return text; yield break; }

    var sentences = text.Split(". ", StringSplitOptions.RemoveEmptyEntries);
    var current = new StringBuilder();
    var currentTokens = 0;

    foreach (var sentence in sentences)
    {
        var tokens = ExtractionPipeline.EstimateTokens(sentence);
        if (currentTokens + tokens > targetTokens && current.Length > 0)
        {
            yield return current.ToString().Trim();
            // overlap: keep the last sentence for continuity
            var last = current.ToString().Trim();
            var lastSentence = last[(last.LastIndexOf('.') + 1)..].Trim();
            current.Clear();
            if (lastSentence.Length > 0) current.Append(lastSentence).Append(". ");
            currentTokens = ExtractionPipeline.EstimateTokens(current.ToString());
        }

        current.Append(sentence).Append(". ");
        currentTokens += tokens;
    }

    if (current.Length > 0) yield return current.ToString().Trim();
}
```

1. Fits already? Return as-is.
2. Split on `". "`, a simple sentence boundary.
3. Accumulate sentences into a `StringBuilder`. When the next one would exceed the target,
   emit the current chunk, then start the next one with the **previous last sentence** (the
   overlap).

Walk through the overlap line: `current` ends with `"... Sentence A. Sentence B. "`. After
`Trim()`, `last` ends with `"Sentence B."`. `LastIndexOf('.')` finds the **final** period
(the one ending B), so `last[(index + 1)..]` is **empty**. The overlap is usually *empty*:
the code looks for the start of the last sentence but finds its end.

:::caution[Overlap rarely happens]
Because every sentence is re-appended with `". "`, the trimmed buffer always ends with `.`,
so `lastSentence` is almost always `""` and **no overlap is carried**. Searching for the
second-to-last `". "` (e.g. `last.LastIndexOf(". ", last.Length - 2)`) would carry the real
last sentence. Also note: a sentence longer than the target is never split further, and
`". "` splitting breaks on abbreviations like "e.g. ".
:::

## `MakeSpec`: embed text and hash

```csharp
private static ChunkSpec MakeSpec(ExtractedBlock block, string text, string kind,
                                  string? heading = null, string? locator = null)
{
    heading ??= block.HeadingPath;
    locator ??= block.Locator;

    var embedText = string.IsNullOrWhiteSpace(heading) ? text : $"{heading}\n\n{text}";

    // Captions carry the same bytes as the figure they describe
    var carriesImage = block.Kind is BlockKind.Image or BlockKind.Caption;

    return new ChunkSpec(
        Text: text,
        EmbedText: embedText,
        HeadingPath: heading,
        Locator: locator,
        Kind: kind,
        ContentHash: Hash(text),
        SourceTitle: null,
        ImageBytes: carriesImage ? block.ImageBytes : null,
        ImageContentType: carriesImage ? block.ImageContentType : null);
}
```

- `heading ??= block.HeadingPath` is null-coalescing assignment: use the argument if given,
  otherwise the block's own.
- **`EmbedText` = breadcrumb + blank line + text.** Stored as `ChunkText` and shown to the model.
  (Embedding currently uses `Text`; see [the worker](../worker/#part-5-chunk-dedupe-embed-persist-images).)
- **Named arguments** (`Text: text, ...`) make a 9-parameter constructor call readable.

```csharp
private static string Hash(string text) =>
    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))));
```

`text.Split((char[]?)null, RemoveEmptyEntries)` splits on **any whitespace**, and joining with
single spaces normalises it. `"Page  1\n of 20"` and `"Page 1 of 20"` hash identically, so the
worker's dedupe catches repeated PDF headers and footers even when their spacing differs.

## Worked example

Input blocks from a PDF:

| Order | Kind | Text | HeadingPath | Locator |
|---|---|---|---|---|
| 0 | Heading | Networking | Networking | p.12 |
| 1 | Text | Every pod gets an IP. | Networking | p.12 |
| 2 | Text | Pods talk directly. | Networking | p.12 |
| 3 | Table | Type \| Port … | Networking | p.13 |
| 4 | Heading | Services | Networking > Services | p.14 |
| 5 | Text | A Service selects pods… | Networking > Services | p.14 |

Output:

| # | Kind | Text | HeadingPath | Locator |
|---|---|---|---|---|
| 0 | text | "Every pod gets an IP.\n\nPods talk directly." | Networking | p.12 |
| 1 | table | "Type \| Port …" | Networking | p.13 |
| 2 | text | "A Service selects pods…" | Networking > Services | p.14 |

## What a test would look like

Since the chunker is pure, it's the easiest class to test. There are no tests for it today:

```csharp
[Fact]
public void Tables_are_never_merged_with_text()
{
    var blocks = new List<ExtractedBlock>
    {
        new(BlockKind.Text,  "Intro.", "A", "p.1", 0),
        new(BlockKind.Table, "a | b",  "A", "p.1", 1),
        new(BlockKind.Text,  "Outro.", "A", "p.1", 2),
    };

    var chunks = new DocumentChunker().Chunk(blocks);

    Assert.Equal(new[] { "text", "table", "text" }, chunks.Select(c => c.Kind));
}
```
