---
title: "The Angular client: architecture"
description: "How ng-study-app is organised — standalone components, feature folders with data-access/ui split, NgRx signal stores, the active-scope store that drives every panel, and the request path from component to API."
sidebar:
  order: 1
---

Repository: `C:\Code\Full Projects\StudyApp\ng-study-app` (Angular 21, ~4,800 lines of TypeScript).
Run with `npm start` → `http://localhost:4200`, talking to `http://localhost:5031/api`
(`src/environments/environment.ts`).

## Folder structure

```text
src/app/
├── app.config.ts            # providers: router, HttpClient, global error listeners
├── app.routes.ts            # '' → AppShellComponent, 'settings/ai' → AiSettingsComponent (lazy)
├── core/
│   ├── models/              # ApiResponse<T>, Scope, ChatScopeTarget
│   ├── services/            # ApiService (envelope unwrapping), IndexingService
│   ├── store/               # ActiveScopeStore — the selected workspace/folder
│   └── theme/               # ThemeService
├── features/
│   ├── workspace/   { data-access/ (model, service, store), ui/ (list, sidebar, dialogs) }
│   ├── folder/      { data-access/, ui/ (tree, node) }
│   ├── note/        { data-access/, ui/ (panel, Tiptap editor) }
│   ├── scribble/    { data-access/, ui/ (panel hosting <excalidraw-widget>) }
│   ├── document/    { data-access/ (polling store), ui/ (panel, viewer) }
│   ├── chat/        { data-access/ (service, store, markdown, citations, thinking), ui/ (chat panel) }
│   └── ai-settings/ { data-access/, ui/ }
├── layout/ui/               # AppShell, WorkspaceSidebar, SubmoduleTabs
└── shared/                  # dialogs, theme settings
```

**Every feature has the same three files in `data-access/`:**

| File | Role | Example |
|---|---|---|
| `*.model.ts` | TypeScript interfaces mirroring the backend DTOs | `Note`, `CreateNoteRequest` |
| `*.service.ts` | Thin HTTP wrapper over `ApiService`, one method per endpoint | `NoteService.getByScope(scope)` |
| `*.store.ts` | NgRx `signalStore`: state + methods that call the service | `NoteStore.loadByScope(scope)` |

`ui/` components inject the **store**, never the service directly. That's a one-way flow:
component → store method → service → API → `patchState` → signals → template.

## The request path

```mermaid
flowchart LR
    C["NotePanelComponent<br/>effect(): scope changed"] -- "noteStore.loadByScope(scope)" --> S["NoteStore<br/>rxMethod + switchMap"]
    S -- "noteService.getByScope(scope)" --> SV["NoteService"]
    SV -- "api.get<Note[]>('/notes', params)" --> A["ApiService<br/>unwrap ApiResponse&lt;T&gt;"]
    A -- "HttpClient GET" --> B["ASP.NET API"]
    B -- "{ isSuccess, data }" --> A
    A -- "Note[]" --> S
    S -- "patchState({ notes })" --> C
```

## Scope drives everything

The shell (`layout/ui/app-shell.component.ts`) has a sidebar (workspaces + folder tree) and four
tabs (Notes · Documents · Scribbles · Chat). Selecting a workspace or folder calls:

```ts
this.activeScope.setScope({ scopeId: id, scopeType: 'Workspace' }, name);
```

```ts
// core/store/active-scope.store.ts
export const ActiveScopeStore = signalStore(
  { providedIn: 'root' },
  withState<ActiveScopeState>({ scope: null, label: null }),
  withComputed(({ scope }) => ({ hasActiveScope: computed(() => scope() !== null) })),
  withMethods(store => ({
    setScope(scope: Scope, label: string) { patchState(store, { scope, label }); },
    clearScope() { patchState(store, { scope: null, label: null }); },
  })),
);
```

Each panel **reacts** to it with an `effect`:

```ts
// note-panel.component.ts
effect(() => {
  const scope = this.activeScope.scope();   // reading a signal inside effect() subscribes to it
  if (scope) this.noteStore.loadByScope(scope);
});
```

This mirrors the backend's model exactly: **content is filed in a scope, and chat is opened
on a scope**.

## Angular concepts used

| Concept | Where | Notes |
|---|---|---|
| **Standalone components** | everywhere | No `NgModule`s. Each component lists its `imports` |
| **Signals** (`signal`, `computed`, `effect`, `input()`) | stores, components | Fine-grained reactivity without zone-heavy change detection |
| **New control flow** (`@if`, `@for`, `@switch`) | templates | Replaces `*ngIf`/`*ngFor` |
| **`inject()`** | services, stores | Function-style DI instead of constructor parameters |
| **Lazy `loadComponent`** | `app.routes.ts` | Each route loads its code on demand |
| **`CUSTOM_ELEMENTS_SCHEMA`** | scribble panel | Allows the `<excalidraw-widget>` web component |

:::note[Leftovers]
`layout/app-shell.component.ts` (outside `ui/`) and `features/workspace/workspace.routes.ts` are an
earlier layout with `/workspaces` routes. Neither is wired into `app.routes.ts`. The active
shell is `layout/ui/app-shell.component.ts`.
:::

## What's missing for the current backend

The backend now requires a JWT on every endpoint, but the client has **no authentication**: no
login page, no token storage, no `HttpInterceptor`. Every request currently returns 401.
[Adding authentication](../adding-authentication/) builds the missing pieces step by step.
