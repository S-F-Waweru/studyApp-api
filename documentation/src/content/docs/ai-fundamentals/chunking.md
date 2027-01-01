---
title: "Chunking"
description: "Why documents are split before embedding, the trade-offs of chunk size and overlap, and the structure-aware strategy StudyApp uses."
sidebar:
  order: 4
---

## Why split at all?

You *could* embed a whole PDF as one vector. It would be useless:

- **One vector can't represent 300 pages.** The meaning of every topic gets averaged into
  one blurry point, and no specific question matches it well.
- **Retrieval needs a unit to return.** You want to put *the paragraph that answers the
  question* into the prompt, not the whole book.
- **Embedding models have input limits** (`nomic-embed-text`: 8,192 tokens; many others
  512).

So you split sources into **chunks**: passages small enough to be about one thing and big
enough to be understandable on their own.

## The trade-offs

| Chunk size | Good | Bad |
|---|---|---|
| Small (50–150 tokens) | Precise matches | Loses context ("it", "this function"), many chunks per answer |
| Medium (300–800 tokens) | Self-contained paragraphs or sections | Sometimes mixes two sub-topics |
| Large (1,500+ tokens) | Full context | Blurry vectors, expensive prompts |

StudyApp targets **~500 tokens (~2,000 characters)** per chunk.

**Overlap** repeats the end of one chunk at the start of the next, so a sentence that
straddles a boundary is still findable. StudyApp keeps the **last sentence** of the
previous chunk when it has to split a long run of text.

## Strategies, from naive to structure-aware

1. **Fixed-size characters with overlap.** Cut every N characters. Simple, but cuts
   sentences, tables and code in half. StudyApp's original `TextChunker` (800 chars, 100
   overlap) is still in the codebase but no longer used.
2. **Sentence or paragraph packing.** Accumulate sentences until the target size. Better
   boundaries.
3. **Structure-aware.** Respect the document's own structure: headings start new chunks,
   tables and code blocks are never split, each chunk remembers its heading path. This is
   what StudyApp's `DocumentChunker` does (pipeline version 3).
4. **Semantic chunking.** Split where embedding similarity between consecutive sentences
   drops. More expensive, sometimes better.

## StudyApp's approach in one picture

Extraction first turns every source into an ordered list of typed **blocks**. The chunker
then packs them:

```mermaid
flowchart LR
    subgraph Blocks["ExtractedBlock[] (ordered)"]
        H1["Heading<br/>Networking"]
        T1["Text<br/>p.12"]
        T2["Text<br/>p.12"]
        TB["Table<br/>p.13"]
        H2["Heading<br/>Services"]
        T3["Text<br/>p.14"]
        IM["Caption<br/>(image)"]
    end
    subgraph Chunks["ChunkSpec[]"]
        C1["text: T1+T2<br/>heading: Networking"]
        C2["table: TB<br/>(atomic)"]
        C3["text: T3<br/>heading: Networking > Services"]
        C4["caption: IM<br/>(atomic, keeps image bytes)"]
    end
    T1 --> C1
    T2 --> C1
    TB --> C2
    T3 --> C3
    IM --> C4
```

The rules (`StudyApp.Infrastructure/Embeddings/DocumentChunker.cs`):

1. **Headings never become chunks.** They flush the buffer and set context for what follows.
2. **Tables, code, images and captions are atomic.** They're emitted whole, never merged,
   never split.
3. **A heading-path change is a boundary.** Text under "Networking" never shares a chunk
   with text under "Storage".
4. **Text is packed up to ~500 tokens**, then split on sentence boundaries with
   one-sentence overlap if a single run overshoots.
5. **The heading path is prepended** to produce `EmbedText`, so the chunk carries the
   section it came from. The prompt sees it, and the vector is meant to (see the caution in
   [Embeddings](../embeddings/#what-gets-embedded)).

## Metadata is as important as text

Each chunk carries **provenance** that makes citations useful:

| Field | Example | Used for |
|---|---|---|
| `SourceTitle` | `k8s-handbook.pdf` | Citation label |
| `HeadingPath` | `Kubernetes > Networking > Services` | Citation, embedding context |
| `Locator` | `p.42`, `slide 3`, `sheet:Overview`, `Networking` (frame name) | "Jump to" in the source |
| `Kind` | `text`, `table`, `code`, `image`, `caption` | Display, future filtering |
| `ContentHash` | SHA-256 of the normalised text | De-duplicating repeated headers and footers |

## Key takeaways

- Chunk so each unit is **about one thing** and **understandable alone**.
- Respect structure: headings are boundaries, tables and code are atomic.
- Store provenance with every chunk. It's what turns "the model said so" into "page 42
  says so".

The full line-by-line walkthrough is in [The chunker](../../indexing/chunker/).
