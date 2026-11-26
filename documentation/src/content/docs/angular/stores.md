---
title: "Signal stores & RxJS concurrency"
description: "The NgRx signalStore pattern used by every feature — withState, withMethods, rxMethod, tapResponse — and how switchMap vs exhaustMap prevent duplicate or stale requests."
sidebar:
  order: 3
---

## Anatomy of a store

`features/note/data-access/note.store.ts`:

```ts
interface NoteState {
  notes: Note[];
  loading: boolean;
  error: string | null;
}

const initialState: NoteState = { notes: [], loading: false, error: null };

export const NoteStore = signalStore(
  { providedIn: 'root' },                       // one app-wide instance, injectable anywhere
  withState(initialState),                      // each property becomes a signal: store.notes(), store.loading()
  withMethods((store, service = inject(NoteService)) => ({
    loadByScope: rxMethod<Scope>(
      pipe(
        tap(() => patchState(store, { loading: true, error: null })),
        switchMap(scope => service.getByScope(scope).pipe(
          tapResponse({
            next: notes => patchState(store, { notes, loading: false }),
            error: (err: Error) => patchState(store, { error: err.message, loading: false }),
          })
        ))
      )
    ),
    // create, update, remove …
  }))
);
```

| Piece | What it does |
|---|---|
| `signalStore(...)` | Builds an injectable class from *features* (`withState`, `withComputed`, `withMethods`) |
| `withState` | State as **signals**. Templates read `store.notes()` and re-render when it changes |
| `patchState(store, {...})` | Immutable partial update |
| `withMethods((store, service = inject(...)) => ...)` | Methods with DI (the default-parameter trick runs `inject` in the injection context) |
| `rxMethod<T>(pipe(...))` | A method you call with a value **or a signal/observable**. Internally an RxJS pipeline that's subscribed for the store's lifetime |
| `tapResponse({ next, error })` | Handles success and error **inside** the inner stream, so one failed request doesn't kill the whole `rxMethod` pipeline |

:::note[Why `tapResponse` matters]
If an error escaped to the outer `pipe`, the `rxMethod`'s subscription would terminate, and every
later `loadByScope` call would silently do nothing. `tapResponse` catches the error on the
**inner** observable, so the outer one keeps working.
:::

## Concurrency: choosing the flattening operator

Every store method picks an operator deliberately:

| Operator | Behaviour when a new call arrives while one is in flight | Used for |
|---|---|---|
| `switchMap` | **Cancel** the previous request, keep the newest | `loadByScope` (only the latest scope matters), `update`, `remove`, `resumeOrStart` |
| `exhaustMap` | **Ignore** the new call until the current one finishes | `create` (double-click creates once), `sendMessage` (no double-send), `upload`, `startNewSession` |
| `concatMap` | Queue them in order | (not used) |
| `mergeMap` | Run all in parallel | (not used) |

Example: clicking through three folders quickly fires three `loadByScope` calls. `switchMap`
unsubscribes from the first two (Angular aborts those HTTP requests), so a slow early response can
never overwrite the list of the folder you ended on.

:::caution[`switchMap` on writes]
`update` and `remove` also use `switchMap`. Two quick edits to **different** notes would cancel the
first HTTP call client-side. The server may or may not have processed it, and the store won't
apply its local change. `mergeMap` (or `concatMap`) is the safer choice for writes to independent
items.
:::

## Optimistic and pessimistic updates

- **Create** waits for the server (it needs the new `id`), then prepends:
  `patchState(store, { notes: [note, ...store.notes()] })`.
- **Update** waits for the 204, then applies the change locally (`{ ...n, ...request, updatedAt: now }`)
  instead of refetching.
- **Chat send** is **optimistic**: the user's message appears immediately with a temporary
  `crypto.randomUUID()` id, before the server responds ([Chat feature](../chat-feature/)).

`WorkspaceStore.update` even mirrors the **server's merge semantics** locally, so the UI matches what
the API stored (condensed here: the original spells out `=== undefined || === null`):

```ts
/** Mirrors the server-side merge semantics locally (undefined/null = keep, "" = clear). */
function applyWorkspaceUpdate(workspace: Workspace, request: UpdateWorkspaceRequest): Workspace {
  return {
    ...workspace,
    name: request.name,
    description: request.description == null ? workspace.description : request.description.trim() || null,
    customInstructions: request.customInstructions == null ? workspace.customInstructions : request.customInstructions.trim() || null,
  };
}
```

## Polling: the document store

Indexing is asynchronous on the server, so the document list is **polled** until every document
reaches a terminal status (`Indexed`, `Unchanged`, `Skipped`, `Failed`):

```ts
const pollIndexStatus = rxMethod<{ scope: Scope; token: number; id?: string }>(
  pipe(
    switchMap(({ scope, token, id }) => {
      const isCurrent = () => store.scopeToken() === token;
      if (!isCurrent()) return EMPTY;

      patchState(store, { polling: true });
      return timer(INDEX_POLL_INTERVAL_MS, INDEX_POLL_INTERVAL_MS).pipe(  // every 2.5 s
        take(INDEX_POLL_MAX_TRIES),                                      // at most 48 times (~2 min)
        takeUntil(stopPoll$),                                            // panel closed / tab hidden
        takeWhile(isCurrent),                                            // scope changed
        exhaustMap(() => service.getByScope(scope)),                     // never overlap polls
        tap(documents => { if (isCurrent()) patchState(store, { documents }); }),
        takeWhile(documents => documents.some(d => (id ? d.id === id : true) && !isIndexTerminal(d.indexStatus)), true),
        finalize(() => patchState(store, { polling: false })),
      );
    }),
  ),
);
```

Read the operators top to bottom as **stop conditions**:

| Operator | Stops polling when… |
|---|---|
| `take(48)` | ~2 minutes passed |
| `takeUntil(stopPoll$)` | the panel unmounted or the browser tab was hidden |
| `takeWhile(isCurrent)` | the user switched scope (the **scope token** changed) |
| `takeWhile(anyPending, true)` | nothing is pending any more (`true` = also emit that final list) |

`exhaustMap` makes sure a slow poll isn't overlapped by the next tick. `finalize` clears the flag
however the stream ended.

The **scope token** is a counter incremented on every scope load. In-flight polls compare it
with the value they started with, so results for a previous scope are never written into the
current list. The comment in the store explains why the counter is a plain variable rather
than a signal read: reading and writing the same signal inside an `effect` would re-trigger it
forever.

This is the client half of the backend's asynchronous indexing design: **202-style "accepted,
check back"** without a push channel.

:::tip[Upgrade path]
Polling every 2.5 s per open panel is simple and robust. Server-sent events or SignalR from the
worker ("document X is now Indexed") would remove the polling, at the cost of a persistent
connection and a backplane when you scale out.
:::
