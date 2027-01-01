---
title: "Retrieval-augmented generation (RAG)"
description: "The RAG pattern end to end: offline indexing, online retrieval and generation, why it beats fine-tuning for private documents, and how it maps onto StudyApp's classes."
sidebar:
  order: 5
---

## The problem RAG solves

You want a model to answer questions about **your** material (lecture notes, a 300-page
handbook, a whiteboard sketch) and to **prove** each claim. The model has never seen
these files, and they don't fit in one prompt.

**Retrieval-augmented generation** solves it in two phases:

1. **Indexing (offline, once per change):** split every source into chunks, embed each
   chunk, store the vectors.
2. **Answering (online, once per question):** embed the question, find the most similar
   chunks, put them in the prompt with labels, ask the model to answer *only from them* and
   cite the labels.

```mermaid
sequenceDiagram
    autonumber
    participant U as User
    participant App as Application
    participant E as Embedding model
    participant DB as Vector store
    participant L as Chat model

    rect rgb(235, 245, 255)
    note over App,DB: Indexing (background)
    App->>App: extract text, split into chunks
    App->>E: embed(chunk)
    E-->>App: vector
    App->>DB: store(chunk, vector, metadata)
    end

    rect rgb(240, 255, 240)
    note over U,L: Answering (per question)
    U->>App: "How do Services route traffic?"
    App->>E: embed(question)
    E-->>App: query vector
    App->>DB: nearest chunks within scope
    DB-->>App: top passages + scores
    App->>L: system: rules + [S1] passage + [S2] passage…<br/>user: question
    L-->>App: "Services select pods by label [S1]…"
    App-->>U: answer + clickable sources
    end
```

## Why not just fine-tune?

| | RAG | Fine-tuning |
|---|---|---|
| Adding a new document | Index it (seconds) | Retrain (hours, money) |
| Deleting a document | Delete its chunks; it's gone | The model may still "remember" it |
| Citations | Natural: you know which chunks were used | Impossible to trace |
| Per-user privacy | Filter retrieval per user/scope | One model knows everyone's data |
| Good at | Facts from specific documents | Style, format, domain vocabulary |

For "answer from my files and show me where", RAG is the right tool. Fine-tuning changes
*how* a model writes, not *what it can cite*.

## The parts of a RAG system, and where they live in StudyApp

| RAG concept | StudyApp class | Chapter |
|---|---|---|
| Source extraction | `TextExtractor` + readers (`PdfTextExtractor`, `OpenXmlTextExtractor`, …) | [Extraction](../../indexing/extraction/) |
| Image understanding | `ImageCaptioner` + `IVisionProvider` | [Image captioning](../../indexing/image-captioning/) |
| Chunking | `DocumentChunker` | [The chunker](../../indexing/chunker/) |
| Embedding | `IEmbeddingService` → `ConfiguredEmbeddingService` → provider | [Configured services](../../ai-providers/settings-and-configured-services/) |
| Vector store | `VectorChunk` table, `VectorChunkRepository` | [Vector storage](../../indexing/vector-storage-and-reindex/) |
| Background indexing | `Channel<DomainEvent>` + `EventProcessingWorker` | [The worker](../../indexing/worker/) |
| Access control for retrieval | `ScopeResolver` → `RetrievalFilter` | [Scope resolver](../../retrieval/scope-resolver/) |
| Retrieval + ranking | `RetrievalService` (hybrid + RRF + caps + budget) | [Retrieval service](../../retrieval/retrieval-service/) |
| Prompt assembly | `SystemPromptBuilder` | [System prompt](../../chat/system-prompt/) |
| Generation | `IChatLlmService` → `ConfiguredChatLlmService` → provider | [Chat service](../../chat/chat-service/) |
| Citations | `RetrievedSource` persisted as `SourcesJson` | [Citations](../../chat/citations/) |

## What makes RAG good or bad

Most RAG quality problems are **retrieval** problems, not model problems. If the right
passage isn't in the prompt, no model can answer correctly. The levers, all of which
StudyApp uses:

1. **Good chunks.** Structure-aware, with heading context ([Chunking](../chunking/)).
2. **Good recall.** Vector search for meaning *plus* keyword search for exact terms
   ([Hybrid search & RRF](../hybrid-search-and-rrf/)).
3. **A relevance floor.** Drop weak matches instead of padding the prompt with noise
   (`RetrievalOptions.MinScore = 0.30`).
4. **Diversity.** No single document may take over the context (`MaxPerSource = 3`).
5. **A budget.** Cap the total source tokens (`MaxContextTokens = 6000`).
6. **Honest prompting.** "If the excerpts don't contain the answer, say so plainly."
7. **Scope.** Search only what this chat is about, which also stops data leaking
   between users.

## The scope is the security boundary

In a multi-user app, retrieval is where data can leak: a vector search over *all* chunks
would happily return another user's notes. StudyApp prevents this by building an
**explicit allow-list** (`RetrievalFilter`) before searching, and by **failing loudly**
(HTTP 409) rather than widening the search when the allow-list is empty:

```csharp
// StudyApp.Application/Chat/ChatService.cs
// 2. NEVER widen silently — a dead scope must fail loudly
if (filter.IsEmpty)
    throw new ScopeUnavailableException("The selected chat scope no longer contains any material.");
```

This principle (*retrieval filters are security, not just relevance*) is the most important
lesson to take into your own projects.

## Key takeaways

- RAG = index offline, retrieve online, generate with labelled sources.
- Retrieval quality decides answer quality.
- Treat the retrieval filter as an **authorization** decision.
