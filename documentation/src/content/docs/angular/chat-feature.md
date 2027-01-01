---
title: "The chat feature"
description: "ChatStore's session lifecycle (resume or start, select, new), optimistic sending, 409 handling, the scope-summary warning, and safe rendering of model output — markdown, thinking extraction and citation chips."
sidebar:
  order: 4
---

Files: `features/chat/data-access/{chat.model, chat.service, chat.store, chat-markdown,
chat-message.utils, chat-sources}.ts` and `features/chat/ui/chat-panel.component.ts`.

## Session lifecycle

```mermaid
stateDiagram-v2
    [*] --> Loading: active scope changes → resumeOrStart(scope)
    Loading --> Resumed: sessions exist → newest + history + scope summary
    Loading --> Created: none → createSession(targets=[scope]) + scope summary
    Resumed --> Chatting
    Created --> Chatting
    Chatting --> Chatting: sendMessage (optimistic)
    Chatting --> Loading: selectSession(other)
    Chatting --> Created: startNewSession(scope)
```

### `resumeOrStart`

```ts
resumeOrStart: rxMethod<Scope>(
  pipe(
    tap(() =>
      // reset fully — a half-switched scope must never post into the previous session
      patchState(store, { session: null, sessions: [], messages: [], scopeSummary: null, loadingHistory: true, error: null }),
    ),
    switchMap(scope =>
      service.getSessions(scope).pipe(
        switchMap(sessions => {
          patchState(store, { sessions });
          if (sessions.length > 0) {
            const latest = [...sessions].sort((a, b) => b.createdAt.localeCompare(a.createdAt))[0];
            patchState(store, { session: latest });
            return forkJoin({ messages: service.getHistory(latest.id), scopeSummary: summaryOf(service, latest.id) });
          }
          return service.createSession(newSessionRequest(scope)).pipe(
            switchMap(session => {
              patchState(store, { session, sessions: [session] });
              return forkJoin({ messages: of([] as ChatMessage[]), scopeSummary: summaryOf(service, session.id) });
            }),
          );
        }),
        tapResponse({
          next: ({ messages, scopeSummary }) => patchState(store, { messages, scopeSummary, loadingHistory: false }),
          error: (err: Error) => patchState(store, { error: err.message, loadingHistory: false }),
        }),
      ),
    ),
  ),
),
```

1. **Reset synchronously first.** While the new scope loads, `session` is `null`, so the composer
   is disabled and nothing can be posted to the previous scope's session.
2. List the scope's sessions. **Resume the newest** (ISO date strings sort correctly with
   `localeCompare`).
3. Load history and the scope summary **in parallel** with `forkJoin`.
4. No sessions → create one targeting the scope:

```ts
function newSessionRequest(scope: Scope) {
  return { title: `Chat — ${new Date().toLocaleString()}`, targets: [scopeToChatTarget(scope)] };
}
// scopeToChatTarget → { targetType: scope.scopeType, targetId: scope.scopeId, includeLinked: false, includeAncestors: false }
```

5. The outer `switchMap` means switching scope mid-load cancels the old chain.

`summaryOf` swallows errors (`catchError(() => of(null))`): **the scope summary is advisory**
and must never block the conversation.

## Sending a message

```ts
sendMessage: rxMethod<string>(
  pipe(
    tap(content => {
      const session = store.session();
      if (!session) return;
      // optimistic append of the user's own message — don't wait for the round trip to show it
      const optimisticUserMessage: ChatMessage = {
        id: crypto.randomUUID(), role: 'user', content, retrievedChunkIds: [],
        createdAt: new Date().toISOString(), sources: null,
      };
      patchState(store, { messages: [...store.messages(), optimisticUserMessage], sending: true, error: null });
    }),
    exhaustMap(content => {
      const session = store.session();
      if (!session) return [];
      return service.sendMessage(session.id, { content }).pipe(
        tapResponse({
          next: assistantMessage => {
            // the endpoint returns only the assistant message — the optimistic
            // user copy above already stands in for the stored user turn
            patchState(store, { messages: [...store.messages(), assistantMessage], sending: false });
            refreshScopeSummary(session.id);
          },
          error: (err: Error) => patchState(store, { error: describeChatError(err), sending: false }),
        }),
      );
    }),
  ),
),
```

- **Optimistic UI**: the question shows instantly. The server stores it too, so after a reload
  history contains the real copy.
- **`exhaustMap`**: Enter pressed twice → one request.
- `return []` inside `exhaustMap`: an empty array is a valid "observable input" that completes
  immediately.
- On error the optimistic message **stays** (it *was* saved server-side in all the error paths
  after session lookup), and the error banner explains what happened.

```ts
/** 409 on send means everything the chat could see was deleted or unindexed. */
function describeChatError(error: Error): string {
  if (error instanceof ApiError && error.statusCode === 409) {
    return 'Everything in this chat’s scope was deleted or is no longer indexed. Start a new chat, or add material and try again.';
  }
  return error.message;
}
```

That's the UI half of the backend's "never widen silently" rule.

## Blocking sends that would 409

```ts
/** A chat whose targets resolve to 0 chunks would 409 on send — block it up front. */
protected readonly scopeEmpty = computed(() => {
  const summary = this.store.scopeSummary();
  return summary !== null && summary.resolvedChunks === 0;
});

protected readonly canSend = computed(() =>
  this.draft().trim().length > 0 && !this.store.sending() && !this.store.loadingHistory() &&
  !!this.store.session() && !this.scopeEmpty());
```

`GET …/scope` returns `resolvedChunks`. With 0, the composer is disabled and a banner offers
"re-check" (`refreshScopeSummary`), useful right after uploading a document that's still indexing.

:::note[Stricter than the server]
The server only returns 409 when the **filter** is empty (no visible targets). A workspace with
targets but no indexed chunks would still answer ("no relevant context found"). The client blocks
in both cases, which is a reasonable UX choice.
:::

## Rendering model output safely

Each assistant message goes through three pure functions, memoised per message list in a `computed`:

```ts
protected readonly renderedMessages = computed<RenderedMessage[]>(() =>
  this.store.messages().map(message => {
    if (message.role === 'user') return { message, thinking: null, html: null, unavailable: false };
    const parts = splitAssistantContent(message.content);              // 1. separate <think>
    return {
      message,
      thinking: parts.thinking,
      html: parts.answer ? linkSourceMarkers(renderAssistantMarkdown(parts.answer)) : null,  // 2. md → 3. chips
      unavailable: this.isUnavailable(message),
    };
  }),
);
```

### 1. Thinking extraction (`chat-message.utils.ts`)

```ts
const THINK_TAG = /<\s*think(?:ing)?\s*>([\s\S]*?)(?:<\s*\/\s*think(?:ing)?\s*>|$)/gi;
const OLLAMA_MARKERS = /Thinking\.\.\.\r?\n([\s\S]*?)\r?\n\.\.\.done thinking\.?/i;
```

Reasoning models (DeepSeek-R1, Qwen3, QwQ) put chain-of-thought inside `<think>…</think>`, and
older Ollama builds use `Thinking... / ...done thinking.` markers. The regexes pull these out, so
the UI can show the reasoning in a collapsible section and render only the answer. `(?:…|$)` also
handles an **unterminated** `<think>` (a truncated reply). The stored content is never modified.

### 2. Markdown (`chat-markdown.ts`)

```ts
const md = new MarkdownIt({ html: false, linkify: true, breaks: true });
export function renderAssistantMarkdown(source: string): string { return md.render(source); }
```

**`html: false` is the security setting.** Raw HTML in the model's reply (which could come from a
prompt-injected document, e.g. `<img src=x onerror=…>`) is escaped, not rendered. The result is
then bound with `[innerHTML]`, which Angular **sanitises again**: defence in depth.

### 3. Citation chips (`chat-sources.ts`)

`[S1]` becomes `<a class="chat-citation" href="#source-1">`, skipping code blocks and existing
links. A delegated click handler maps it to `message.sources[0]`. Full walkthrough in
[Citations end to end](../../chat/citations/#4-the-client-renders-chips).

### "Assistant unavailable" messages

```ts
protected isUnavailable(message: ChatMessage): boolean {
  return message.role === 'assistant' && message.content.startsWith('(Assistant unavailable');
}
```

The backend stores provider failures as normal assistant messages. The client styles them as
warnings by prefix. That works, but a dedicated field (e.g. `status: "error"`) in
`ChatMessageDto` would be a sturdier contract than string matching.
