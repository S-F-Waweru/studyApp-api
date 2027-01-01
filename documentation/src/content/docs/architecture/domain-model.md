---
title: "The domain model"
description: "Every entity and enum in StudyApp.Domain — what each field means, how they relate, and the design choices behind scopes, targets and chunks."
sidebar:
  order: 5
---

## Entity relationships

```mermaid
erDiagram
    AppUser ||--o{ Workspace : owns
    Workspace ||--o{ Folder : contains
    Folder ||--o{ Folder : "parent of"
    Workspace ||--o{ Note : "scope (Workspace)"
    Folder ||--o{ Note : "scope (Folder)"
    Workspace ||--o{ Scribble : scope
    Workspace ||--o{ Document : scope
    Note }o--o{ Scribble : NoteScribbleLink
    Note ||--o{ VectorChunk : "source"
    Scribble ||--o{ VectorChunk : "source"
    Document ||--o{ VectorChunk : "source"
    AppUser ||--o{ ChatSession : owns
    ChatSession ||--o{ ChatSessionScope : targets
    ChatSession ||--o{ ChatMessage : contains
    AppUser ||--o{ RefreshToken : has
```

:::note[Polymorphic "scope"]
Notes, scribbles, documents and chat sessions don't have a `FolderId` *and* a `WorkspaceId`.
They have a **`ScopeId` + `ScopeType`** pair, where `ScopeType` is `Workspace` or `Folder`.
That makes "file this anywhere" one column pair. The cost: the database can't enforce the
reference with a foreign key, so the application checks it
(`IScopeResolver.EnsureScopeAccessibleAsync`).
:::

## Ownership marker

```csharp
// StudyApp.Domain/Entities/IOwnedEntity.cs
public interface IOwnedEntity
{
    Guid? OwnerUserId { get; set; }
}
```

Implemented by `Workspace`, `Note`, `Scribble`, `Document` and `ChatSession`. `AppDbContext`
stamps it on insert and filters every query by it
([AppDbContext & ownership](../../data/appdbcontext-and-ownership/)). It's nullable only so
rows created before authentication existed could be migrated. New rows always get an owner.

## Content entities

### `Workspace`

| Field | Type | Meaning |
|---|---|---|
| `Id` | `Guid` | Primary key (generated in C#: `= Guid.NewGuid()`) |
| `Name` | `string` (≤ 200) | Display name |
| `Description` | `string?` (≤ 2,000) | Shown in the system prompt as "Description:" |
| `CustomInstructions` | `string?` (≤ 4,000) | **Pinned into every chat prompt in this workspace** ("explain like I'm new") |
| `OwnerUserId` | `Guid?` | Owner (FK to `AspNetUsers`, `Restrict` on delete) |

### `Folder`

`WorkspaceId`, optional `ParentFolderId` (self-reference, `Restrict` on delete) and `Name`.
Folders have no owner column. They **inherit** ownership through their workspace in the
query filter.

### `Note`

`Title` (≤ 300) and `Content` (Markdown, unbounded), filed by `ScopeId`/`ScopeType`. Notes
have **no** index-status columns; the worker re-indexes them on every change.

### `Scribble`

| Field | Meaning |
|---|---|
| `CanvasData` | Raw Excalidraw scene JSON, stored as `jsonb`, as-is |
| `ExtractedText` | Legacy field, reset to `null` on update, never filled by the current pipeline |
| `IndexStatus`, `ExtractionError`, `IndexedAt`, `ChunkCount` | Indexing state, shown in the UI |
| `ContentHash` | Fingerprint of the **extracted** content (not the raw scene), so moving a shape doesn't re-index |

### `Document`

| Field | Meaning |
|---|---|
| `Filename` | Original name (≤ 300) |
| `StoragePath` | Path relative to `files/`, e.g. `documents/{id}_{filename}` |
| `ContentType` | MIME type from the upload request (the comment says "sniffed", but the controller stores the client-reported type; the *extractor* sniffs magic bytes) |
| `SizeBytes`, `PageCount` | Metadata |
| `IndexStatus`, `ExtractionError`, `IndexedAt`, `ChunkCount`, `ContentHash` | Indexing state; hash = SHA-256 of the raw bytes |

### `NoteScribbleLink`

A pure join table (composite key `NoteId + ScribbleId`): "this drawing belongs with this
note". It's the **only** coupling between notes and scribbles, and it drives
`IncludeLinked` in chat targets.

## The AI entities

### `VectorChunk`: the heart of retrieval

```csharp
public class VectorChunk
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceId { get; set; }
    public string SourceType { get; set; } = default!;   // "note" | "scribble" | "document"
    public Guid ScopeId { get; set; }
    public string ScopeType { get; set; } = default!;     // "workspace" | "folder"
    public string ChunkText { get; set; } = default!;

    public string? SourceTitle { get; set; }
    public string? HeadingPath { get; set; }              // "Kubernetes > Networking > Services"
    public string? Locator { get; set; }                  // "p.42" | "sheet:Overview" | "frame:Networking"
    public string Kind { get; set; } = "text";            // text | table | code | image | caption
    public int ChunkIndex { get; set; }
    public int TokenCount { get; set; }
    public string? ImagePath { get; set; }
    public string ContentHash { get; set; } = "";
    public int PipelineVersion { get; set; } = 1;

    public Vector Embedding { get; set; } = default!;      // vector(768)
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
```

Design points:

- **Denormalised scope.** `ScopeId`/`ScopeType` are copied from the source at indexing time,
  so a scope filter needs no join.
- **Strings, not enums,** for `SourceType`/`ScopeType` (lower-case). They mirror what the
  events carry and keep the SQL filters simple.
- **No `OwnerUserId`.** Chunks aren't covered by the ownership query filter. Retrieval is
  safe only because every query is restricted by an explicit `RetrievalFilter` built from
  ids that already passed the ownership filter. This is the most important invariant in
  the codebase ([Scope resolver](../../retrieval/scope-resolver/)).
- **`ChunkText` stores the *embed text*** (heading path + text), which is also what the
  model sees in the prompt.
- **`PipelineVersion`** marks which extraction/chunking version produced the chunk, which
  drives re-indexing.

### `ChatSession`, `ChatSessionScope`, `ChatMessage`

```mermaid
classDiagram
    class ChatSession {
      Guid Id
      Guid? OwnerUserId
      Guid ScopeId  "owning location, for listing"
      ScopeType ScopeType
      string Title
      List~ChatSessionScope~ Targets
    }
    class ChatSessionScope {
      Guid ChatSessionId
      ChatScopeType TargetType
      Guid TargetId
      bool IncludeLinked
      bool IncludeAncestors
    }
    class ChatMessage {
      Guid Id
      ChatRole Role
      string Content
      List~Guid~ RetrievedChunkIds  "uuid[]"
      string? SourcesJson  "persisted citations"
    }
    ChatSession "1" --> "*" ChatSessionScope
    ChatSession "1" --> "*" ChatMessage
```

- A session has **targets** (what it may read) separate from its **owning location**
  (where it's listed). A chat about one PDF is listed under the PDF's folder.
- `ChatSessionScope`'s key is `(ChatSessionId, TargetType, TargetId)`, so adding the same
  target twice is a no-op.
- `RetrievedChunkIds` is a Postgres `uuid[]` column, and `SourcesJson` stores the full
  citation list so sources survive a page reload.

### `AiSettings`

A single-row table holding provider type, base URL, model and optional API key for each of
the three roles (chat, embedding, vision), plus `Guardrails` and `SystemPromptTemplate`. It
also defines `EmbeddingDimension = 768`.

:::caution[API keys are stored in plain text]
`ChatApiKey`, `EmbeddingApiKey` and `VisionApiKey` are ordinary `varchar(500)` columns.
The settings API only ever returns a masked preview (`••••abcd`). Anyone with database
access can still read the keys. For production, encrypt them with ASP.NET Core Data
Protection or keep them in a secret store.
:::

### `RefreshToken`

One row per issued refresh token: `UserId`, `FamilyId`, `TokenHash` (SHA-256 hex, unique),
`ExpiresAtUtc`, `RevokedAtUtc`, `ReplacedByTokenId` and `RevocationReason`. Explained in
[Refresh-token rotation](../../auth/refresh-token-rotation/).

## Enums

| Enum | Values | Stored as |
|---|---|---|
| `ScopeType` | `Workspace`, `Folder` | string |
| `ChatScopeType` | `Workspace = 0`, `Folder = 1`, `Document = 2`, `Note = 3`, `Scribble = 4` | string |
| `ChatRole` | `User`, `Assistant` | string |
| `IndexStatus` | `Pending`, `Extracting`, `Indexed`, `Unchanged`, `Skipped`, `Failed` | string |
| `AiProviderType` | `Ollama`, `OpenAiCompatible` | string |

`HasConversion<string>()` stores enums as text: readable in `psql`, and safe if someone
reorders the enum members later. Over HTTP, `JsonStringEnumConverter` serialises them as
strings too (`"scopeType": "Folder"`).

:::caution[Gap]
`IndexStatus.Unchanged` is never written. When the fingerprint matches, the worker logs and
returns without marking the row.
:::
