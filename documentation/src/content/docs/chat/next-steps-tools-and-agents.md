---
title: "Next steps: tools & agents"
description: "Where an AI integration goes after RAG — function calling, the tool loop, the safety rules, and which agents fit StudyApp — designed on top of the existing abstractions."
sidebar:
  order: 5
---

StudyApp today is a **prompt chain**: resolve scope → retrieve → prompt → answer, in a fixed
order. The next steps in an AI integration journey are **tools** (the model asks your code to
run a function) and **agents** (a loop in which the model decides which tools to call until
it's done). This page shows how they'd fit this codebase. None of it is implemented yet.

## What a tool actually is

1. **A description you send**: name, purpose and a JSON Schema for the arguments.
2. **A decision the model makes**: instead of answering, it replies "call `search_library`
   with `{"query": "kube-proxy"}`".
3. **Your code runs it** and sends the result back as a `tool` message, and the model continues.

**The model never executes anything.** It emits JSON. Your process decides whether to run it,
with which permissions, and what to feed back. That distinction is the whole security model.

## Why the current contracts can't do it

```csharp
Task<string> GenerateReplyAsync(string systemPrompt, IEnumerable<ChatTurn> history, string userMessage);
public record ChatTurn(string Role, string Content); // "user" | "assistant"
```

A `string` result has no room for "the model wants to call a tool", and `ChatTurn` can't carry
tool calls or results. The change is **additive**:

```csharp
public record ToolCall(string Id, string Name, string ArgumentsJson);
public record ToolDefinition(string Name, string Description, string ParametersJsonSchema);
public record ChatCompletion(string? Content, IReadOnlyList<ToolCall> ToolCalls)
{
    public bool WantsTools => ToolCalls.Count > 0;
}

public record ChatTurn(string Role, string Content)          // "user" | "assistant" | "tool"
{
    public IReadOnlyList<ToolCall>? ToolCalls { get; init; } // on an assistant turn
    public string? ToolCallId { get; init; }                 // on a tool-result turn
}

// everything a tool may touch — note: no DbContext, and the scope is already resolved
public record ToolContext(Guid ChatSessionId, Guid UserId, RetrievalFilter Filter, int MaxResultChars = 8_000);

public interface ITool
{
    string Name { get; }
    string Description { get; }
    string ParametersJsonSchema { get; }
    Task<string> InvokeAsync(string argumentsJson, ToolContext context, CancellationToken ct = default);
}
```

Both providers would serialise `tools` in the request and parse `tool_calls` in the response.
Ollama and the OpenAI format use nearly the same JSON.

## The loop

```csharp
public async Task<string> RunAsync(string system, List<ChatTurn> turns, ToolContext ctx, CancellationToken ct)
{
    const int MaxSteps = 6;
    for (var step = 0; step < MaxSteps; step++)
    {
        var completion = await _llm.GenerateAsync(system, turns, _registry.Definitions, ct);
        if (!completion.WantsTools) return completion.Content ?? "";

        turns.Add(new ChatTurn("assistant", completion.Content ?? "") { ToolCalls = completion.ToolCalls });

        foreach (var call in completion.ToolCalls.Take(4))                 // budget per step
        {
            string result;
            try   { result = await _registry.Get(call.Name).InvokeAsync(call.ArgumentsJson, ctx, ct); }
            catch (Exception ex) { result = $"Tool error: {ex.Message}"; }   // errors are data for the model

            result = result.Length > ctx.MaxResultChars ? result[..ctx.MaxResultChars] : result;
            turns.Add(new ChatTurn("tool", $"<untrusted>\n{result}\n</untrusted>") { ToolCallId = call.Id });
        }
    }
    return "(Stopped: step limit reached.)";
}
```

```mermaid
sequenceDiagram
    participant S as ChatService
    participant L as Chat model
    participant T as Tool (search_library)
    S->>L: system + history + question + tool definitions
    L-->>S: tool_call search_library {"query":"kube-proxy iptables"}
    S->>T: InvokeAsync(args, ToolContext{Filter})
    T-->>S: 5 passages (scoped by Filter)
    S->>L: + tool result (untrusted)
    L-->>S: final answer with [S#] citations
```

## Rules that keep tools safe

1. **Never accept a scope from the model.** No `workspaceId` argument, ever. Scope comes from
   `ToolContext.Filter`, built by `ScopeResolver` from rows the user owns. Otherwise one injected
   PDF could read another user's library.
2. **Read tools first.** Every write tool multiplies risk.
3. **Writes need a human in the loop.** `create_note` should return a *proposal* the UI confirms.
4. **Tool results are untrusted text**, the same attack surface as retrieved excerpts.
5. **Budget everything:** steps, calls per step, characters per result, total tokens.
6. **Log every call:** session, step, tool, argument hash, duration, outcome.

## Tools that fit StudyApp

| Tool | Kind | Backed by | Why |
|---|---|---|---|
| `search_library` | read | `IRetrievalService` + `ToolContext.Filter` | The model can refine a search instead of accepting the first 8 chunks |
| `read_chunk` | read | `IVectorChunkRepository` | "Expand on [S3]" |
| `list_folder_tree` | read | `IFolderRepository` | Structural questions retrieval can't answer |
| `get_index_status` | read | `ISourceIndexStatusRepository` | "Why can't you find my PDF?" (often `Failed`) |
| `create_note` | write, **confirm** | `INoteService` | Save an answer as a note |

## Agents = goal + tools + prompt + stopping rule

Once the loop exists, an "agent" is configuration plus a long-running host, not a framework:

| Agent | Tools | Output | Risk |
|---|---|---|---|
| **Ingest troubleshooter** (build first) | `get_index_status`, `reindex_source` | Diagnosis per failed source | Low, idempotent |
| **Study coach** | `search_library`, `read_chunk`, `list_folder_tree` | Ordered study plan + gaps, cited | Low, read-only |
| **Quiz generator** | `search_library`, `read_chunk` | Questions, each citing a chunk; uncited ones dropped | Low (citations are the quality gate) |
| **Library organiser** (build last) | `list_*`, `propose_move`, `propose_rename` | Proposals only, applied by a confirmed endpoint | Medium |

Runs longer than an HTTP request belong in the **same pattern as indexing**: an `AgentRun` row
(status, steps, tokens, output JSON), a `Channel<AgentRunRequested>`, and a `BackgroundService`
with a DI scope per run. The client polls `GET /api/agents/runs/{id}`, exactly as it polls
document index status today.

:::tip[The reusable lesson]
Everything that makes StudyApp's RAG safe carries over to tools and agents unchanged: the
**retrieval filter as data**, **untrusted-content framing**, **provider abstraction**, and
**background work with persisted status**. Build those first in any AI project, and tools
and agents become incremental features.
:::
