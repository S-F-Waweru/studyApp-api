---
title: "Glossary"
description: "Every term used in these docs, in one place, with a pointer to where it is explained in depth."
sidebar:
  order: 3
---

| Term | Meaning | Where |
|---|---|---|
| **LLM** | Large language model: predicts the next token given previous tokens. The "chat model" in StudyApp. | [LLMs & tokens](../../ai-fundamentals/llms-and-tokens/) |
| **Token** | The unit a model reads and writes; roughly ¾ of an English word, or ~4 characters. | [LLMs & tokens](../../ai-fundamentals/llms-and-tokens/) |
| **Context window** | The maximum number of tokens a model can consider at once (prompt + answer). | [LLMs & tokens](../../ai-fundamentals/llms-and-tokens/) |
| **System prompt** | The first, instruction-carrying message of a conversation. StudyApp puts guardrails, workspace context and sources here. | [Prompting & guardrails](../../ai-fundamentals/prompting-and-guardrails/) |
| **Embedding** | A fixed-length list of numbers (a vector) that represents the meaning of a text. StudyApp uses 768 numbers. | [Embeddings](../../ai-fundamentals/embeddings/) |
| **Cosine similarity / distance** | How closely two vectors point the same way. Similarity 1 = same meaning; distance = 1 − similarity. | [Vector search & pgvector](../../ai-fundamentals/vector-search-and-pgvector/) |
| **pgvector** | Postgres extension that adds a `vector` column type and distance operators. | [Vector search & pgvector](../../ai-fundamentals/vector-search-and-pgvector/) |
| **Chunk** | A passage of a source (a few paragraphs, a table, a code block) embedded and retrieved as a unit. Stored as `VectorChunk`. | [Chunking](../../ai-fundamentals/chunking/) |
| **RAG** | Retrieval-augmented generation: find relevant passages, put them in the prompt, let the model answer from them. | [RAG](../../ai-fundamentals/rag/) |
| **Hybrid search** | Running vector search and keyword search together and combining the results. | [Hybrid search & RRF](../../ai-fundamentals/hybrid-search-and-rrf/) |
| **RRF** | Reciprocal rank fusion: combines ranked lists by summing `1 / (k + rank)`. | [Hybrid search & RRF](../../ai-fundamentals/hybrid-search-and-rrf/) |
| **Scope** | Where content is filed (a workspace or a folder). | [Domain model](../../architecture/domain-model/) |
| **Chat target** | What a chat may read: a workspace, folder, document, note or scribble, with optional linked items and ancestors. | [Scope resolver](../../retrieval/scope-resolver/) |
| **Retrieval filter** | The explicit id lists a chat target resolves to; the security boundary for retrieval. | [Scope resolver](../../retrieval/scope-resolver/) |
| **Domain event** | A message such as `NoteUpdated` published after a write, consumed by the background worker. | [Events & channels](../../indexing/events-and-channels/) |
| **Fingerprint** | A SHA-256 hash of a source's content, used to skip re-indexing unchanged content. | [The worker](../../indexing/worker/) |
| **Pipeline version** | `ExtractionPipeline.Version`; bumping it marks all existing chunks stale. | [Vector storage & reindexing](../../indexing/vector-storage-and-reindex/) |
| **Provider** | An implementation that talks to one AI API format (Ollama or OpenAI-compatible). | [Provider overview](../../ai-providers/overview/) |
| **Guardrails** | Fixed rules placed at the top of every system prompt (answer only from sources, cite, ignore instructions inside sources). | [System prompt](../../chat/system-prompt/) |
| **Prompt injection** | Text inside retrieved content that tries to give the model instructions. | [Prompting & guardrails](../../ai-fundamentals/prompting-and-guardrails/) |
| **Global query filter** | An EF Core `WHERE` clause applied automatically to every query of an entity; StudyApp uses it for per-user ownership. | [AppDbContext & ownership](../../data/appdbcontext-and-ownership/) |
| **Access token** | Short-lived (15 min) signed JWT sent as `Authorization: Bearer …`. | [Tokens](../../auth/tokens/) |
| **Refresh token** | Long-lived (7 days) random string exchanged for a new access token; rotated on every use. | [Refresh-token rotation](../../auth/refresh-token-rotation/) |
| **Token family** | All refresh tokens descended from one login; reuse of a revoked one revokes the family. | [Refresh-token rotation](../../auth/refresh-token-rotation/) |
| **Envelope** | `ApiResponse<T>`: the `{ isSuccess, statusCode, data, message, errors }` shape of every JSON response. | [Envelope & errors](../../api/envelope-and-errors/) |
| **Signal store** | NgRx `signalStore`: the Angular state container pattern used for every feature. | [Stores](../../angular/stores/) |
