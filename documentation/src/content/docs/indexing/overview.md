---
title: "Indexing pipeline overview"
description: "The full journey of a note, scribble or document from HTTP request to searchable vectors — the asynchronous design, the stages, the statuses, and the invariants that keep the index correct."
sidebar:
  order: 1
---

## Why asynchronous?

Indexing one PDF can take **minutes**: parse 200 pages, caption 30 diagrams with a vision
model, embed 400 chunks one HTTP call at a time. If an upload request waited for all that,
it would time out, block a server thread, and fail completely when the model server hiccups.

StudyApp splits the work:

- **The HTTP request** validates, stores the row (and file), publishes an event and returns
  in milliseconds with `IndexStatus = Pending`.
- **A background worker** does the AI work and updates the status as it goes. The client
  **polls** the document list until the status is terminal.

## The whole pipeline

```mermaid
flowchart TB
    subgraph Request["HTTP request (scoped)"]
        A["NotesController / ScribblesController /<br/>DocumentsController"] --> B["NoteService / ScribbleService /<br/>DocumentService"]
        B --> C["Repository: INSERT/UPDATE row<br/>(Document: save bytes first)"]
        B --> D["IEventPublisher.PublishAsync(DomainEvent)"]
    end

    D --> Q[["Channel&lt;DomainEvent&gt;<br/>bounded 10,000 · DropOldest · single reader"]]

    subgraph Worker["EventProcessingWorker (singleton, new DI scope per event)"]
        Q --> E{"*Deleted?"}
        E -- yes --> DEL["DeleteBySourceIdAsync<br/>(remove chunks)"]
        E -- no --> F["1 · FingerprintAsync (SHA-256)"]
        F --> G{"same hash AND<br/>same pipeline version?"}
        G -- yes --> SKIP["log 'Unchanged', return"]
        G -- no --> H["mark Extracting + store hash"]
        H --> I["2 · ExtractAsync → ExtractedBlock[]<br/>(readers + vision captions)"]
        I --> J{"failure / empty?"}
        J -- failure --> FAIL["mark Failed + error"]
        J -- empty --> SK["mark Skipped"]
        J -- ok --> K["3 · DocumentChunker.Chunk → ChunkSpec[]"]
        K --> L["dedupe by ContentHash"]
        L --> M["embed each chunk<br/>(+ save image bytes)"]
        M --> N["4 · ReplaceForSourceAsync<br/>(transaction: delete old, insert new)"]
        N --> O["mark Indexed + chunk/page count"]
    end
```

## The stages, and where each is explained

| # | Stage | Class | Page |
|---|---|---|---|
| 0 | Publish | `NoteService`, `ScribbleService`, `DocumentService` → `ChannelEventPublisher` | [Events & channels](../events-and-channels/) |
| 1 | Consume + fingerprint | `EventProcessingWorker`, `TextExtractor.FingerprintAsync` | [The worker](../worker/) |
| 2 | Extract | `TextExtractor`, `FileTypeDetector` | [Extraction](../extraction/) |
| 2a | Read formats | `PdfTextExtractor`, `OpenXmlTextExtractor`, `SpreadsheetTextExtractor`, `MarkdownTextExtractor`, `ScribbleCanvasExtractor` | [Format readers](../readers/) |
| 2b | Caption images | `TextExtractor.CaptionImagesAsync`, `ImageCaptioner` | [Image captioning](../image-captioning/) |
| 3 | Chunk | `DocumentChunker` | [The chunker](../chunker/) |
| 4 | Embed + store | `IEmbeddingService`, `VectorChunkRepository.ReplaceForSourceAsync`, `SourceIndexStatusRepository` | [Vector storage & reindexing](../vector-storage-and-reindex/) |

## Index statuses

```mermaid
stateDiagram-v2
    [*] --> Pending: row created / updated
    Pending --> Extracting: worker picked it up, fingerprint changed
    Extracting --> Indexed: chunks replaced
    Extracting --> Failed: extraction error / unsupported type
    Extracting --> Skipped: nothing extractable
    Pending --> Pending: fingerprint unchanged (no status write)
    Indexed --> Pending: content updated / reindex requested
```

Only **documents and scribbles** have status columns. Notes don't; the UI shows no indexing
state for them.

:::caution[Stuck in "Extracting"]
If an embedding call throws (model down, wrong dimensions), the exception escapes
`ProcessAsync`, the worker's outer `catch` logs it, and **the row stays `Extracting`**.
The client polls for ~2 minutes and then gives up. Wrapping stages 3–4 in a `try/catch` that
marks `Failed` with the message would make these failures visible.
:::

## Invariants the pipeline maintains

1. **The index never goes half-empty.** All new chunks are embedded *before* the old ones are
   touched, and the swap happens in one transaction.
2. **Unchanged content isn't re-embedded.** The fingerprint (+ pipeline version) check runs
   before any expensive work, which keeps Excalidraw autosave cheap.
3. **Deletes remove vectors.** Every `*Deleted` event deletes the source's chunks. A service
   that deletes a row without publishing one leaves "ghost" chunks that can still be cited.
4. **Pipeline changes re-index.** Bump `ExtractionPipeline.Version` whenever extraction or
   chunking changes, so `POST /api/indexing/reindex` finds every stale source.

## Labs for this chapter

- [Lab 3: build a background indexer](../lab-background-indexer/) (`Channel<T>` + worker +
  chunker + pgvector)
- [Lab 6: an image captioner](../lab-vision-captioner/)
