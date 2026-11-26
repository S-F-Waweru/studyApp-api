---
title: "The project at a glance"
description: "What StudyApp does, the big picture of its architecture, and the two flows that everything else serves."
sidebar:
  order: 2
---

## What StudyApp does

StudyApp is a study workspace with an AI assistant that **only answers from your own
material and cites it**.

- You create **workspaces** (for example "Kubernetes course") and nest **folders** inside them.
- Inside a workspace or folder you write **notes** (Markdown), draw **scribbles**
  (Excalidraw canvases, including pasted screenshots) and upload **documents**
  (PDF, Word, PowerPoint, Excel, Markdown, text, images).
- Everything you add is **indexed** in the background: text is extracted, images are
  described by a vision model, the content is split into chunks, and each chunk is turned
  into a vector (an *embedding*) stored in Postgres with the pgvector extension.
- You open a **chat** on a workspace, folder or single item. Each question searches only
  that scope, and the model answers with markers like `[S1]` that link back to the exact
  page, slide, sheet or frame.

## The big picture

```mermaid
flowchart TB
    subgraph Client["Angular 21 client (ng-study-app)"]
        UI["Workspaces · Notes · Scribbles · Documents · Chat"]
    end

    subgraph Api["ASP.NET Core 10 Web API (studyApp-api)"]
        C["Controllers<br/>ApiResponse envelope · JWT auth"]
        S["Application services<br/>NoteService · ChatService · RetrievalService · ScopeResolver"]
        Q[["Channel&lt;DomainEvent&gt;<br/>in-memory queue"]]
        W["EventProcessingWorker<br/>(BackgroundService)"]
    end

    subgraph Data["Postgres 17 + pgvector"]
        T[("Workspaces, Notes, Documents,<br/>Chat, Identity tables")]
        V[("VectorChunks<br/>vector(768)")]
    end

    subgraph AI["Model providers (configurable)"]
        CH["Chat model"]
        EM["Embedding model<br/>nomic-embed-text"]
        VI["Vision model"]
    end

    FS[("Local file storage<br/>files/")]

    UI -- "HTTP + JSON" --> C --> S
    S -- "read/write rows" --> T
    S -- "publish event" --> Q --> W
    W -- "extract" --> FS
    W -- "caption images" --> VI
    W -- "embed chunks" --> EM
    W -- "replace chunks" --> V
    S -- "embed question,<br/>search" --> V
    S -- "prompt + sources" --> CH
```

## The two flows everything serves

### Flow A — content in, gets indexed

1. The client saves a note (`POST /api/notes`).
2. `NoteService` writes the row and **publishes a `NoteCreated` event**, then returns
   immediately. The user never waits for AI work.
3. `EventProcessingWorker` picks the event up from the channel, checks a fingerprint (skip
   if nothing changed), extracts structured blocks, chunks them, embeds each chunk, and
   atomically replaces the note's old chunks.

Chapter 4 walks through every step.

### Flow B — question in, cited answer out

1. The client sends a message to a chat session.
2. `ChatService` turns the session's targets into a **retrieval filter**: the explicit list of
   workspaces, folders and items this chat may read.
3. The question is embedded and searched two ways (vector similarity and keyword full-text),
   the two result lists are fused, and the best passages are chosen within a token budget.
4. `SystemPromptBuilder` assembles guardrails + workspace context + labelled sources
   (`[S1]`, `[S2]`, …), the chat model answers, and the sources are stored with the message.

Chapters 5 and 6 walk through every step.

## The repositories

| Repository | Path | Contents |
|---|---|---|
| `studyApp-api` | `C:\Code\Full Projects\StudyApp\studyApp-api` | The .NET solution (5 projects), Docker files, these docs (`documentation/`) |
| `ng-study-app` | `C:\Code\Full Projects\StudyApp\ng-study-app` | The Angular 21 client |

## Size, to set expectations

- Backend: about **7,000 lines** of hand-written C# across ~150 files (migrations excluded).
- Frontend: about **4,800 lines** of TypeScript.

That is small enough to read completely, and these docs cover all of it.
