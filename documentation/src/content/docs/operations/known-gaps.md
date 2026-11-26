---
title: "Known gaps & review findings"
description: "Every issue found while documenting the code, in one prioritised list with file locations and suggested fixes — plus how this compares with the older PROJECT_MASTER_GUIDE gap list."
sidebar:
  order: 5
---

Everything here was found by reading the code while writing these docs (branch
`feat/auth-hardening`, commit `0047d41`). Each item links to the page that explains it. None of
it is architectural: they're all "the next commit".

## Security

| # | Issue | Where | Fix |
|---|---|---|---|
| S1 | **Untrusted upload file name used in the storage path** (and echoed in `Content-Disposition`). No size or type limit on uploads | `DocumentsController.Upload` → `DocumentService.UploadAsync` → `LocalFileStorage.SaveAsync` | `Path.GetFileName` + strip invalid characters, check the full path stays under the root, `[RequestSizeLimit]`, extension allow-list. [File storage](../../data/file-storage/) |
| S2 | **`GET /api/folders/{id}/descendants` runs the raw CTE on any id**, leaking another user's sub-folder ids | `FolderService.GetDescendantScopeIdsAsync` | Ownership-filtered `GetByIdAsync` first, 404 if null. [Folder CTEs](../../data/folder-ctes/) |
| S3 | **The Angular client has no authentication.** Every call is 401 against the current API | `ng-study-app` | [Adding authentication](../../angular/adding-authentication/) |
| S4 | Admin role from `Auth:AdminEmails` syncs **only on login**. A removed admin keeps admin tokens via refresh for up to 7 days | `AuthService.RefreshAsync` | Call `SyncAdminRoleAsync` in refresh too. [Tokens](../../auth/tokens/) |
| S5 | AI provider API keys stored in plain text | `AiSettings` | Data Protection or a secret store. [Domain model](../../architecture/domain-model/) |
| S6 | CORS origin hard-coded to `http://localhost:4200` | `Program.cs` | Move to config |
| S7 | Placeholder injection: workspace instructions containing `{retrieved_context}` get sources substituted there | `SystemPromptBuilder.BuildAsync` | Single-pass templating. [System prompt](../../chat/system-prompt/) |

## Correctness: AI pipeline

| # | Issue | Where | Effect | Fix |
|---|---|---|---|---|
| A1 | **Markdown reader keeps only the first inline of each paragraph/heading** | `MarkdownTextExtractor` | Text after the first bold/link/code/line break is never indexed; lists and quotes skipped | Concatenate all inlines (or `Markdown.ToPlainText`), visit nested blocks. [Readers](../../indexing/readers/) |
| A2 | **Folder CTEs open an already-open connection** | `FolderRepository.GetDescendantIdsAsync`, `GetAllFolderIdsInWorkspaceAsync` | Multi-target chats fail with a misleading 404 | Check `connection.State` (as `GetAncestorIdsAsync` does) or use `SqlQuery<Guid>`. [Folder CTEs](../../data/folder-ctes/) |
| A3 | Heading breadcrumb isn't embedded (`spec.Text` embedded, `spec.EmbedText` stored) | `EventProcessingWorker` | Weaker vectors for context-dependent paragraphs | Embed `EmbedText`. Bump the pipeline version. [Worker](../../indexing/worker/#part-5-chunk-dedupe-embed-persist-images) |
| A4 | Scribble images added twice → captioned twice | `TextExtractor.ExtractScribbleAsync` | Double vision cost, duplicate caption chunks | Remove the extra `Concat`. [Extraction](../../indexing/extraction/#scribbles) |
| A5 | Chunk overlap almost never carried (`LastIndexOf('.')` finds the end, not the start, of the last sentence) | `DocumentChunker.SplitBySentences` | Boundary sentences harder to find | Search the previous `". "`. [Chunker](../../indexing/chunker/) |
| A6 | Embedding / extraction exceptions leave the source **stuck in `Extracting`** | `EventProcessingWorker.ProcessAsync` | UI spinner times out with no error shown | `try/catch` → mark `Failed` with the message. [Overview](../../indexing/overview/) |
| A7 | `Failed`/`Skipped` keep the **previous** chunks | Worker | Chat can cite content that was replaced or erased | Delete chunks on `Skipped` (and probably `Failed`) |
| A8 | Content hash stored before indexing succeeds | Worker (`MarkAsync(Extracting, contentHash)`) | A failed re-index may later be skipped as "unchanged" | Store the hash with `Indexed` only |
| A9 | Huge tables are one atomic chunk | `SpreadsheetTextExtractor`, chunker | Exceeds embedding input. Consumes the whole retrieval budget | Split tables into row groups, repeating the header |
| A10 | Keyword search uses AND semantics | `websearch_to_tsquery` | Long natural questions get no keyword hits → vector-only | OR-query for the keyword leg. [Search queries](../../retrieval/search-queries/) |
| A11 | No query condensation for follow-ups | `ChatService` | "And how is that configured?" retrieves poorly | Rewrite with history before embedding |
| A12 | Ollama default context length can silently truncate the prompt | provider config | Sources/system prompt dropped | Set `num_ctx` (Modelfile or `options`). [LLMs & tokens](../../ai-fundamentals/llms-and-tokens/) |
| A13 | `IndexStatus.Unchanged` never written | Worker | Enum value unused | Mark it on fingerprint skip (documents/scribbles) |
| A14 | Single-source reindex is a no-op when nothing changed. Switching **embedding model** isn't detected | `IndexReindexService` | Mixed-model vectors after a model change | Clear `ContentHash` before re-queueing. Re-embed all on model change. [Reindexing](../../indexing/vector-storage-and-reindex/) |
| A15 | `DropOldest` channel can drop `*Deleted` events. Queue lost on restart | `Program.cs` channel | Ghost chunks, sources stuck `Pending` | Delete chunks synchronously, or a transactional outbox. [Events](../../indexing/events-and-channels/) |

## Robustness & API contract

| # | Issue | Where | Fix |
|---|---|---|---|
| R1 | `SendMessage` maps every `InvalidOperationException` to **404** (embedding down, CTE error) | `ChatController` | Specific exception types + one global filter. [Envelope](../../api/envelope-and-errors/) |
| R2 | Chat model **timeouts** aren't caught → 500, message saved without reply | providers / `ChatService` | Catch `TaskCanceledException` (not caller-cancelled) as "unavailable". [Ollama](../../ai-providers/ollama/) |
| R3 | `GET …/scope` for an unknown session → 500 | `ChatController.GetScope` | Catch or use `ResourceNotFoundException` |
| R4 | 401/403/500 bodies aren't the envelope | auth challenge, `UseExceptionHandler` | Custom `JwtBearerEvents.OnChallenge`/`OnForbidden`, envelope in the exception handler |
| R5 | Deleting a workspace/folder doesn't cascade (rows, files, chunks orphaned). A folder with sub-folders → 500 | `WorkspaceService`, `FolderService` | Cascade through services so each item publishes its delete. [Repositories](../../data/repositories/) |
| R6 | Registration fails (500) if SMTP is down, after the user was created | `AuthService.RegisterAsync` | Queue email, or catch and log. [Roles & email](../../auth/roles-and-email/) |
| R7 | No length validation on request DTOs → 500 on over-long titles | DTO records | `[StringLength]` attributes |
| R8 | No pagination on list endpoints | repositories | `skip`/`take` or keyset paging |
| R9 | No health endpoint (packages referenced, not wired) | `Program.cs` | `AddHealthChecks().AddNpgSql(...)` |
| R10 | Caption failures swallowed silently | `ImageCaptioner` | Log at Warning |
| R11 | `TextExtractor` loads whole files into memory | `ExtractDocumentAsync` | Stream where readers allow, and add upload limits |
| R12 | Windows-style `\` in stored document paths | `LocalFileStorage.SaveAsync` | Normalise to `/` |
| R13 | No vector (HNSW) or full-text (GIN) indexes | migrations | Add when data grows. [Vector search](../../ai-fundamentals/vector-search-and-pgvector/) |

## Cleanup

- Dead code: `TextChunker`, `LoggingEventPublisher`, `ChatService.TopK` and `BuildSources`,
  `SystemPromptBuilder.Build` (sync-over-async), `DocumentChunker.OverlapRatio`,
  `IVectorChunkRepository.GetByIdsAsync`, `I*Repository.GetByScopesAsync`, the unused
  `IFileStorage` in `ImageCaptioner`, and `ReplaceAsync` (no endpoint).
- Debug `Console.WriteLine` in `NotesController` and `ScribblesController`.
- Copy-paste 404 messages ("Note not found" in workspace/folder controllers).
- Unused package `Microsoft.Extensions.Identity.Core` in Application.
- Empty migrations 6 and 8.
- Angular: legacy `layout/app-shell.component.ts` and `workspace.routes.ts`.
- Typos in public names (`IWorkrepository`, `GetByIsAsync`, `CreateWorspaceRequest`, `api-responce.models.ts`).

## Compared with `PROJECT_MASTER_GUIDE.md` §10

The older guide's gap list is **partly outdated**:

| Guide says | Now |
|---|---|
| "Ownership is not enforced" | ✅ **Fixed**: global query filters, stamping, scope checks, tests |
| "No tests" | ✅ **Fixed**: 28 tests focused on ownership and auth |
| "`ScopeResolver` does not check workspace existence" | ✅ **Fixed**: every target goes through `IsVisibleAsync` |
| Health checks not wired | ❌ Still open (R9) |
| `TextChunker` dead, `TopK`/`BuildSources` unused, sync `Build` | ❌ Still open (Cleanup) |
| `IndexStatus.Unchanged` never set | ❌ Still open (A13) |
| Vision settings not in the API | ❌ Still open |
| Debug `Console.WriteLine` | ❌ Still open (only the controllers now) |
| No retry on AI calls | ❌ Still open (consider `Microsoft.Extensions.Http.Resilience`) |
| No pagination, no upload limit, whole-file memory, local disk only | ❌ Still open |

New findings not in the guide: S1, S2, S4, S7, A1–A12, A14, A15, R1–R7, R12.
