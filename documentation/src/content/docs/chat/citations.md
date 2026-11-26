---
title: "Citations end to end"
description: "How a [S1] marker travels from RetrievalService through the prompt, the model, SourcesJson persistence and the API, to a clickable chip in the Angular chat."
sidebar:
  order: 3
---

Citations are what make a RAG answer **verifiable**. In StudyApp they're a contract shared by
five components:

```mermaid
flowchart LR
    A["RetrievalService<br/>assigns S1..Sn"] --> B["SystemPromptBuilder<br/>[S1] header + text"]
    B --> C["Chat model<br/>writes '...by label [S1]'"]
    C --> D["ChatService<br/>stores Content + SourcesJson"]
    D --> E["API<br/>ChatMessageDto.Sources[]"]
    E --> F["Angular<br/>[S1] → chip → open source"]
```

## 1. Labels are positions

`RetrievalService` labels the budgeted chunks `S1`, `S2`, … in fused-score order. A label means
something **only within one message**: `[S1]` in message 5 and `[S1]` in message 7 can be
different passages.

## 2. The prompt teaches the format

The guardrails say "Cite every factual claim with its label, e.g. [S1]", and every source block
starts with `[S1] document "…" · p.42 · …`. Models copy formats they see, so the explicit example
matters.

## 3. Persisted with the message

```csharp
RetrievedChunkIds = retrieval.Chunks.Select(c => c.Id).ToList(),
SourcesJson = JsonSerializer.Serialize(retrieval.Sources)
```

`SourcesJson` looks like:

```json
[
  { "Label": "S1", "ChunkId": "…", "SourceId": "…", "SourceType": "document",
    "Title": "k8s-handbook.pdf", "Locator": "p.42", "HeadingPath": "Networking > Services", "Score": 0.0328 }
]
```

`JsonSerializer.Serialize` without options writes **PascalCase**. Reading it back with
`JsonSerializer.Deserialize<List<RetrievedSource>>` matches case-sensitively, which works
because the same type writes and reads it. Over HTTP, ASP.NET's default camelCase applies:

```json
"sources": [{ "label": "S1", "chunkId": "…", "sourceType": "document", "title": "k8s-handbook.pdf", "locator": "p.42", "headingPath": "Networking > Services", "score": 0.0328 }]
```

:::note[Why store the metadata and not just chunk ids]
Chunks are **replaced** on every re-index (new ids). If a message stored only chunk ids, its
citations would break the first time the document was re-indexed. Storing title, locator and
heading path freezes what the user saw at answer time. `RetrievedChunkIds` remains as an audit
trail.
:::

## 4. The client renders chips

From `ng-study-app/src/app/features/chat/data-access/chat-sources.ts`:

```ts
/** Code blocks and existing links are left untouched so markers inside them stay literal. */
const PROTECTED_BLOCKS = /(<(?:a|pre|code)\b[^>]*>[\s\S]*?<\/(?:a|pre|code)>)/gi;
const TAG_OR_MARKER = /(<[^>]+>)|\[S(\d+)\]/g;

function decorateSegment(segment: string): string {
  return segment.replace(TAG_OR_MARKER, (match, tag, index) => {
    if (tag) return tag;                                    // leave HTML tags alone
    return `<a class="chat-citation" href="#source-${index}">[S${index}]</a>`;
  });
}

export function linkSourceMarkers(html: string): string {
  return html
    .split(PROTECTED_BLOCKS)                                // capturing group → protected parts at odd indices
    .map((segment, position) => (position % 2 === 1 ? segment : decorateSegment(segment)))
    .join('');
}
```

1. The answer is first rendered from Markdown to HTML (`markdown-it`, `html: false`).
2. `split` with a **capturing** regex keeps the separators. Protected `<a>`, `<pre>` and `<code>`
   elements land at odd indices and are left as-is, so `[S1]` inside a code sample stays literal.
3. In the other segments, `[S1]` becomes `<a class="chat-citation" href="#source-1">`. The
   alternation `(<[^>]+>)|…` matches whole tags first, so a marker is never replaced *inside* an
   attribute.

## 5. Clicks are delegated

```ts
protected onMarkdownClick(event: MouseEvent, message: ChatMessage) {
  const anchor = (event.target as Element | null)?.closest('a[href^="#source-"]');
  if (!anchor) return;
  event.preventDefault();
  const index = Number(anchor.getAttribute('href')?.replace('#source-', '') ?? 0);
  const source = message.sources?.[index - 1];        // S1 → sources[0]
  if (source) this.openSource(source);
}
```

One click handler on the message container (event delegation) maps `#source-N` to
`message.sources[N-1]`, the persisted metadata of **that** message. Documents open their raw file
(`/api/documents/{id}/content`) in a new tab. Notes and scribbles show a toast pointing to their
tab.

## What can go wrong

| Symptom | Cause |
|---|---|
| Model cites `[S9]` with 8 sources | Hallucinated label. The chip renders, but `sources[8]` is undefined, so the click does nothing |
| No citations at all | Weak model or an edited template without the citation instruction |
| Citation points at stale text | The document changed after the answer. Expected: citations reflect answer time |
| PDF opens on page 1, not p.42 | The content endpoint serves the raw file. `#page=42` isn't appended. A small improvement: `getContentUrl(id) + '#page=' + n` for PDFs |
