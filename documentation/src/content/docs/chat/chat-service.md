---
title: "ChatService, line by line"
description: "Creating multi-target chat sessions and the full SendMessageAsync RAG flow — persist, resolve scope, fail loudly, embed, retrieve, history, prompt, generate, persist with sources — plus its failure modes."
sidebar:
  order: 1
---

`StudyApp.Application/Chat/ChatService.cs` orchestrates everything from chapters 3–5. It
contains no AI-vendor code, no SQL and no HTTP, only the RAG algorithm.

## Constants and dependencies

```csharp
public class ChatService : IChatService
{
    private const int TopK = 6;          // unused: retrieval sizing lives in RetrievalOptions
    private const int HistoryLimit = 12; // v1 rule: last N messages, no summarization yet

    public ChatService(
        IChatSessionRepository sessions,  IChatMessageRepository messages,
        IVectorChunkRepository vectorChunks, IEmbeddingService embedder,
        IScopeResolver scopeResolver,     IChatLlmService llm,
        ISystemPromptBuilder promptBuilder, IRetrievalService retrieval) { ... }
```

Eight interfaces, each one step of the pipeline.

## `CreateSessionAsync`

```csharp
public async Task<ChatSessionDto> CreateSessionAsync(CreateChatSessionRequest request)
{
    var targets = (request.Targets ?? new List<ChatScopeTargetDto>())
        .Select(t => new ScopeTarget(t.TargetType, t.TargetId, t.IncludeLinked, t.IncludeAncestors))
        .ToList();

    // legacy callers still send ScopeId/ScopeType
    if (targets.Count == 0 && request.ScopeId is not null && request.ScopeType is not null)
        targets.Add(new ScopeTarget(
            request.ScopeType == ScopeType.Folder ? ChatScopeType.Folder : ChatScopeType.Workspace,
            request.ScopeId.Value));

    if (targets.Count == 0)
        throw new InvalidOperationException("A chat session needs at least one scope target.");

    await _scopeResolver.ValidateTargetsAsync(targets); // never create a chat against a dead target

    // owning location for listing: the first workspace/folder target, else the item's folder
    var (scopeId, scopeType) = await ResolveOwningScopeAsync(targets);

    var session = new ChatSession
    {
        ScopeId = scopeId,
        ScopeType = scopeType,
        Title = request.Title,
        Targets = targets.Select(t => new ChatSessionScope
        {
            TargetType = t.TargetType, TargetId = t.TargetId,
            IncludeLinked = t.IncludeLinked, IncludeAncestors = t.IncludeAncestors
        }).ToList()
    };

    await _sessions.AddAsync(session);
    return ToSessionDto(session);
}
```

1. **Map DTOs to `ScopeTarget`s.** The API shape (`ChatScopeTargetDto`) stays separate from the
   internal type.
2. **Backwards compatibility:** old clients send `{ scopeId, scopeType }` instead of `targets`,
   which is converted to a single target.
3. **At least one target**, or 400.
4. **`ValidateTargetsAsync`**: every target must be visible to the caller (ownership-filtered).
   This is what stops a user creating a chat over someone else's folder id.
5. **Owning location**: where the session is *listed* (`GET /api/chat/sessions?scopeId=…`).
   `ResolveOwningScopeAsync` takes the first workspace or folder target, else the filing location
   of the first item target.
6. Insert the session **with its target rows** in one `SaveChanges` (EF inserts the children
   through the navigation collection). `OwnerUserId` is stamped by `AppDbContext`.

## `SendMessageAsync`: the RAG flow

```mermaid
sequenceDiagram
    autonumber
    participant C as ChatController
    participant S as ChatService
    participant DB as Postgres
    participant R as ScopeResolver
    participant E as Embedding model
    participant RS as RetrievalService
    participant P as SystemPromptBuilder
    participant L as Chat model

    C->>S: SendMessageAsync(sessionId, content)
    S->>DB: load session + Targets
    S->>DB: INSERT user message
    S->>R: ResolveAsync(targets)
    R-->>S: RetrievalFilter
    alt filter empty
        S-->>C: ScopeUnavailableException → 409
    end
    S->>E: embed(question)
    S->>RS: RetrieveAsync(question, vector, filter)
    RS-->>S: chunks + sources [S1..Sn]
    S->>DB: last 12 messages
    S->>P: BuildAsync(owning scope, retrieval)
    P-->>S: system prompt
    S->>L: GenerateReplyAsync(system, history, question)
    L-->>S: reply (or "(Assistant unavailable: …)")
    S->>DB: INSERT assistant message + RetrievedChunkIds + SourcesJson
    S-->>C: ChatMessageDto with Sources
```

### 1. Load the session, save the question

```csharp
public async Task<ChatMessageDto> SendMessageAsync(Guid chatSessionId, SendMessageRequest request)
{
    var session = await _sessions.GetByIdAsync(chatSessionId)
        ?? throw new InvalidOperationException("Chat session not found");

    var userMessage = new ChatMessage { ChatSessionId = chatSessionId, Role = ChatRole.User, Content = request.Content };
    await _messages.AddAsync(userMessage);
```

- `GetByIdAsync` **includes `Targets`**. The repository's comment explains that a bare
  `FindAsync` would return an empty collection and every send would 409.
- The session lookup is ownership-filtered: someone else's session id → `null` → 404.
- The **user message is persisted first**, so the conversation history is complete even if
  everything after it fails.

### 2. Re-resolve the scope every message

```csharp
    // 1. re-resolve every message: new material appears without recreating the chat
    var targets = session.Targets
        .Select(t => new ScopeTarget(t.TargetType, t.TargetId, t.IncludeLinked, t.IncludeAncestors))
        .ToList();

    var filter = await _scopeResolver.ResolveAsync(targets);

    // 2. NEVER widen silently — a dead scope must fail loudly
    if (filter.IsEmpty)
        throw new ScopeUnavailableException("The selected chat scope no longer contains any material.");
```

The filter is **not cached** on the session. A folder created after the chat started is included
on the next message, and a deleted target drops out. The empty check is the security rule from
[Scope resolver](../../retrieval/scope-resolver/#empty-means-failure-not-search-everything).

### 3. Embed and retrieve

```csharp
    var queryEmbedding = await _embedder.EmbedAsync(request.Content, EmbeddingPurpose.Query);
    var retrieval = await _retrieval.RetrieveAsync(request.Content, queryEmbedding, filter);
```

The **raw question** is embedded and used for keyword search. There's no query rewriting.

:::note[Follow-up questions]
A follow-up like "and how is that configured?" is embedded **without** the earlier turns, so
"that" carries no meaning and retrieval suffers. A common upgrade is **query condensation**: ask
the chat model to rewrite the follow-up into a standalone question using the history, then embed
the rewrite. It costs one extra (small) LLM call per message.
:::

### 4. History

```csharp
    var recent = await _messages.GetRecentAsync(chatSessionId, HistoryLimit);
    var history = recent
        .Where(m => m.Id != userMessage.Id)
        .Select(m => new ChatTurn(m.Role == ChatRole.User ? "user" : "assistant", m.Content));
```

- The last 12 messages, in chronological order (the repository reverses its `DESC` query).
- **The just-saved question is excluded**, because providers append it as the final `user`
  message. Since it was counted in the 12, the history is effectively the **previous 11**.
- `history` is a **lazy** `IEnumerable`: it's enumerated when the provider builds its message
  list.
- Earlier assistant messages are included with their `[S1]` markers, but the sources they refer
  to aren't. The model may see `[S2]` in history that now means a *different* passage. The
  guardrails tell it to cite the current labels.

### 5. Prompt and generation

```csharp
    var systemPrompt = await _promptBuilder.BuildAsync(session.ScopeId, session.ScopeType, retrieval);

    string reply;
    try { reply = await _llm.GenerateReplyAsync(systemPrompt, history, request.Content); }
    catch (InvalidOperationException ex) { reply = $"(Assistant unavailable: {ex.Message})"; }
```

- The prompt uses the session's **owning location** for workspace context (name, description,
  custom instructions). See [System prompt](../system-prompt/).
- **Provider failures become a message, not an exception.** The user sees
  `(Assistant unavailable: Could not reach the Ollama-compatible endpoint at … )` in the
  conversation, and the Angular UI styles messages starting with `(Assistant unavailable` as
  warnings. History stays a clean user/assistant alternation.

### 6. Persist the answer with its sources

```csharp
    var assistantMessage = new ChatMessage
    {
        ChatSessionId = chatSessionId,
        Role = ChatRole.Assistant,
        Content = reply,
        RetrievedChunkIds = retrieval.Chunks.Select(c => c.Id).ToList(),
        // persisted so citations survive a reload, not just the live response
        SourcesJson = JsonSerializer.Serialize(retrieval.Sources)
    };
    await _messages.AddAsync(assistantMessage);

    return ToDto(assistantMessage, retrieval.Sources);
}
```

- `RetrievedChunkIds` (`uuid[]`): an audit trail of exactly which chunks were in the prompt.
- `SourcesJson`: the full citation metadata (label, title, locator, heading, score) as JSON, so
  `[S1]` still links correctly after a reload, even if the chunk is later re-indexed or deleted.
- The endpoint returns **only the assistant message**. The client shows the user's own message
  optimistically.

## Failure modes, summarised

| Failure | What happens | HTTP |
|---|---|---|
| Session not found / not yours | `InvalidOperationException` before saving anything | 404 |
| All targets gone | User message saved, then `ScopeUnavailableException` | 409 |
| Embedding endpoint down / wrong dims | User message saved, then `InvalidOperationException` from the embedder | **404** (misleading: the controller maps every `InvalidOperationException` to 404) |
| Folder CTE double-open (multi-target) | User message saved, then `InvalidOperationException` | **404** (see [Scope resolver](../../retrieval/scope-resolver/)) |
| Chat model unreachable / HTTP error | Reply = `(Assistant unavailable: …)` | 200 |
| Chat model **timeout** (> 5 min) | `TaskCanceledException` isn't caught; user message saved without a reply | 500 |

:::tip[Improvement]
Catch embedding failures alongside the LLM call (or map them to 503), and in `ChatController`
distinguish "session not found" (404) from "dependency failed" (502/503). A dedicated
`ResourceNotFoundException` for the missing session (already handled globally) would make the
remaining `InvalidOperationException`s unambiguous.
:::

## The other methods

| Method | What it does |
|---|---|
| `GetHistoryAsync(id, count = 50)` | Last 50 messages, chronological. Each assistant DTO deserialises `SourcesJson` back into `Sources` |
| `GetScopeSummaryAsync(id)` | Resolves the filter and runs `CountAsync`, so the UI can warn "this chat can't see anything" before sending. Throws `InvalidOperationException` for an unknown session, which the controller doesn't catch (500) |
| `GetSessionsByScopeAsync(scopeId, type)` | Sessions listed under a location, newest first. Targets are loaded but **not returned** (the DTO gets `null`), as the Angular model notes |

Dead code: `TopK` and `BuildSources` (superseded by `RetrievalService`). `_vectorChunks` is used
only for `CountAsync`.
