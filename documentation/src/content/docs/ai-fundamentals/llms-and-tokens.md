---
title: "LLMs, tokens and context windows"
description: "What a large language model actually does, what tokens are, why the context window is the central constraint of every AI integration, and how StudyApp budgets for it."
sidebar:
  order: 1
---

## What an LLM is

A **large language model** is a function that, given a sequence of *tokens*, returns a
probability for every possible next token. Generating text is a loop:

1. Feed the tokens so far.
2. Pick the next token from the probabilities (the most likely one, or a random draw
   weighted by them; the *temperature* setting controls how random).
3. Append it and repeat until the model emits an end token or a length limit is hit.

Everything a chat model "knows" comes from two places:

- **Its weights**, learned during training on a huge text corpus. This knowledge is frozen
  at a cut-off date, is not specific to *your* files, and can be confidently wrong
  (*hallucination*).
- **The prompt** you send at request time. This is the only place you can inject fresh,
  private, verifiable information.

RAG (chapter 1.5) is the discipline of putting the *right* information into the prompt.

## Chat format: roles

Chat APIs don't take one string. They take a list of **messages**, each with a **role**:

| Role | Purpose | In StudyApp |
|---|---|---|
| `system` | Instructions and context the model should follow for the whole conversation | Guardrails + workspace context + retrieved sources |
| `user` | What the person typed | The question |
| `assistant` | What the model said earlier | The previous answers (history) |

The model is stateless: **every request re-sends the whole conversation**. "Memory" is
just you including earlier messages. StudyApp includes the last 12 stored messages
(`ChatService.HistoryLimit`).

This is the exact list StudyApp builds before calling any provider
(`StudyApp.Infrastructure/Ai/OllamaChatProvider.cs`):

```csharp
var messages = new List<object> { new { role = "system", content = systemPrompt } };
messages.AddRange(history.Select(h => (object)new { role = h.Role, content = h.Content }));
messages.Add(new { role = "user", content = userMessage });
```

## Tokens

Models don't read characters or words; they read **tokens**: frequent fragments of text
from a fixed vocabulary (often 32k–200k entries). Common words are one token; rare words
are split into several:

```text
"Kubernetes networking"  →  ["K", "uber", "netes", " networking"]
```

Rules of thumb for English: **1 token ≈ 4 characters ≈ ¾ of a word**. Code, non-English
text and numbers use more tokens per character.

Tokens matter because **everything is measured in them**: price (per million tokens), speed
(tokens per second), and the context window.

### How StudyApp estimates tokens

StudyApp doesn't run a real tokenizer. It uses the 4-characters rule
(`StudyApp.Application/Embeddings/ExtractionPipeline.cs`):

```csharp
// Rough token estimate; good enough for budgeting. Swap for a real tokenizer later.
public static int EstimateTokens(string text) => Math.Max(1, text.Length / 4);
```

`Math.Max(1, …)` makes sure even an empty string counts as one token, so a sum of chunks
never stays at zero. This estimate drives two decisions:

- the **chunk size** target (~500 tokens per chunk, [chunker](../../indexing/chunker/));
- the **retrieval budget** (at most 6,000 tokens of sources per prompt,
  [retrieval service](../../retrieval/retrieval-service/)).

:::tip[Design decision]
An estimate that is off by ±25% is fine for budgeting, because the budget leaves plenty of
headroom in the model's context window. Use a real tokenizer (for example the
`Microsoft.ML.Tokenizers` package) when you need exact limits, for example when you pack a
prompt to within a few hundred tokens of the maximum.
:::

## The context window

The **context window** is the maximum number of tokens (prompt + generated answer) a model
can handle in one request. It ranges from about 4k tokens for small local models to more
than 1M for large hosted ones.

Everything you send competes for it:

```mermaid
flowchart LR
    subgraph Window["Context window (e.g. 32k tokens)"]
        G["Guardrails<br/>~100"] --> W["Workspace context<br/>~0–1,000"] --> S["Retrieved sources<br/>≤ 6,000"] --> H["History<br/>12 messages"] --> Q["Question"] --> A["Answer<br/>(generated)"]
    end
```

Three consequences shape every RAG system:

1. **You can't send all your documents.** A 300-page PDF is ~150k tokens. You have to
   *select*. That's what retrieval does.
2. **More context isn't always better.** Models pay less attention to the middle of long
   prompts ("lost in the middle"), and irrelevant passages invite wrong answers. That's
   why StudyApp keeps only passages that pass a relevance threshold, caps how many come
   from one source, and stops at a token budget.
3. **Cost and latency grow with prompt size.** Every token in the prompt is processed
   on every request.

:::caution[Local-model gotcha]
Ollama runs models with a **default context length** (often 2,048–4,096 tokens, depending on
version) unless you raise `num_ctx`. If the prompt is longer, Ollama silently drops the
oldest tokens, which are the system prompt and your sources. StudyApp doesn't set
`num_ctx` (see [Ollama provider](../../ai-providers/ollama/)). With a 6,000-token source
budget, set the model's context length to at least 8k–16k in Ollama.
:::

## Non-streaming vs streaming

A model generates tokens one at a time, so an API can either:

- **wait and return the whole answer** (`"stream": false`), which StudyApp does, or
- **stream** tokens as they are generated (server-sent events / chunked JSON), so the UI
  can show text appearing.

Non-streaming is simpler: one HTTP response, one database write. The cost is perceived
latency: the user stares at a spinner until the whole answer exists. That's why the
`ai-chat` `HttpClient` has a 5-minute timeout and the Angular chat call allows 300 s.

## Reasoning ("thinking") models

Some models (DeepSeek-R1, Qwen3, QwQ and others) write a chain of thought before answering,
often wrapped in `<think>…</think>`. StudyApp stores the raw reply. The Angular client
separates the thinking text from the answer for display
([chat feature](../../angular/chat-feature/)).

## Key takeaways

- An LLM predicts tokens; its built-in knowledge is frozen and generic. The **prompt** is
  your only lever for private, current facts.
- Chat APIs are **stateless**: you re-send system instructions, history and question every
  time.
- The **context window** is a hard budget. RAG is about spending it on the right passages.
