---
title: "Endpoint reference"
description: "Every HTTP endpoint StudyApp exposes — method, route, auth, request, response and status codes — in one table per controller."
sidebar:
  order: 2
---

Base URL: `http://localhost:5031/api`. Every endpoint requires `Authorization: Bearer <access token>`
unless marked **anonymous**. JSON bodies are camelCase, and enums are strings (`"Workspace"`, `"Folder"`).
Interactive docs: `http://localhost:5031/scalar` (Development).

## Auth: `/api/auth`

| Method | Route | Auth | Body | Success | Errors |
|---|---|---|---|---|---|
| GET | `/registration` | anonymous | – | **200** `{ mode }`: `Open`, `InviteOnly`, `Setup` or `Closed` | |
| POST | `/register` | anonymous · `account` limit | `{ email, password, displayName?, inviteToken? }` | **201** `AuthTokenDto` (or **202** `{ message }` when confirmation required) | 400 no valid invitation / weak password / duplicate, 429 |
| POST | `/login` | anonymous · `login` limit | `{ email, password }` | 200 `AuthTokenDto` | 401 invalid, 403 unconfirmed, 429 |
| POST | `/refresh` | anonymous | `{ refreshToken }` | 200 `AuthTokenDto` (new pair) | 401 |
| POST | `/logout` | anonymous | `{ refreshToken }` | 204 | — |
| POST | `/logout-all` | user | — | 204 | 401 |
| GET | `/me` | user | — | 200 `UserDto` | 401, 404 |
| POST | `/change-password` | user | `{ currentPassword, newPassword }` | 204 | 400 |
| POST | `/forgot-password` | anonymous · `account` | `{ email }` | 202 `{ message }` (always) | 429 |
| POST | `/reset-password` | anonymous · `account` | `{ email, token, newPassword }` | 204 | 400 |
| POST | `/confirm-email` | anonymous · `account` | `{ userId, token }` | 204 | 400 |
| POST | `/resend-confirmation` | anonymous · `account` | `{ email }` | 202 `{ message }` (always) | 429 |

```json
// AuthTokenDto
{
  "accessToken": "eyJ…", "expiresAtUtc": "2026-11-26T09:15:00Z",
  "refreshToken": "q3V…", "refreshTokenExpiresAtUtc": "2026-12-03T09:00:00Z",
  "user": { "id": "…", "email": "…", "displayName": "…", "emailConfirmed": true, "roles": ["Admin"] }
}
```

## Workspaces: `/api/workspaces`

| Method | Route | Body | Success | Errors |
|---|---|---|---|---|
| POST | `/` | `{ name, description?, customInstructions? }` | 201 `WorkSpaceDto` + `Location` | 400 |
| GET | `/` | — | 200 `WorkSpaceDto[]` (yours, newest first) | |
| GET | `/{id}` | — | 200 `WorkSpaceDto` | 404 |
| PUT | `/{id}` | `{ name, description?, customInstructions? }` (`null` = keep, `""` = clear) | 204 | 404 |
| DELETE | `/{id}` | — | 204 | 404 |

## Folders: `/api/folders`

| Method | Route | Body / query | Success | Errors |
|---|---|---|---|---|
| POST | `/` | `{ workspaceId, parentFolderId?, name }` | 201 `FolderDto` | 404 foreign workspace/parent |
| GET | `/{id}` | — | 200 `FolderDto` | 404 |
| GET | `/?workspaceId=&parentFolderId=` | omit `parentFolderId` for root level | 200 `FolderDto[]` | |
| GET | `/{id}/descendants` | — | 200 `Guid[]` (self + all sub-folders) | see [Folder CTEs](../../data/folder-ctes/) caution |
| PUT | `/{id}` | `{ name }` | 204 | 404 |
| DELETE | `/{id}` | — | 204 | 404, 500 if it has sub-folders |

## Notes: `/api/notes`

| Method | Route | Body / query | Success | Errors |
|---|---|---|---|---|
| POST | `/` | `{ scopeId, scopeType, title, content }` | 201 `NoteDto` → **queues indexing** | 404 foreign scope |
| GET | `/{id}` | — | 200 `NoteDto` | 404 |
| GET | `/?scopeId=&scopeType=` | — | 200 `NoteDto[]` | |
| PUT | `/{id}` | `{ title, content }` | 204 → re-index | 404 |
| DELETE | `/{id}` | — | 204 → chunks removed | 404 |

## Scribbles: `/api/scribbles`

| Method | Route | Body / query | Success | Errors |
|---|---|---|---|---|
| POST | `/` | `{ scopeId, scopeType, title, canvasData }` | 201 `ScribbleDto` → indexing | 404 |
| GET | `/{id}` | — | 200 `ScribbleDto` | 404 |
| GET | `/?scopeId=&scopeType=` | — | 200 `ScribbleDto[]` | |
| PUT | `/{id}` | `{ title, canvasData }` | 204 → re-index (fingerprint-skipped if text unchanged) | 404 |
| DELETE | `/{id}` | — | 204 | 404 |
| POST | `/{id}/link/{noteId}` | — | 204 | 404 either end not yours |
| DELETE | `/{id}/link/{noteId}` | — | 204 | |

## Documents: `/api/documents`

| Method | Route | Body / query | Success | Errors |
|---|---|---|---|---|
| POST | `/upload` | **multipart**: `scopeId`, `scopeType`, `file` | 200 `DocumentDto` (`indexStatus: "Pending"`) | 404 foreign scope |
| GET | `/?scopeId=&scopeType=` | — | 200 `DocumentDto[]` (poll for status) | |
| GET | `/{id}/content` | — | 200 **raw file** with `Content-Type` + `Content-Disposition` | 404 |
| DELETE | `/{id}` | — | 204 → file + row + chunks removed | 404 |

```json
// DocumentDto
{ "id": "…", "scopeId": "…", "scopeType": "Folder", "filename": "k8s.pdf", "createdAt": "…",
  "contentType": "application/pdf", "indexStatus": "Indexed", "chunkCount": 412, "pageCount": 280,
  "extractionError": null, "indexedAt": "…" }
```

## Chat: `/api/chat`

| Method | Route | Body / query | Success | Errors |
|---|---|---|---|---|
| POST | `/sessions` | `{ title, targets: [{ targetType, targetId, includeLinked, includeAncestors }] }` (legacy: `scopeId`, `scopeType`) | 200 `ChatSessionDto` (with targets) | 400 no/invalid targets |
| GET | `/sessions?scopeId=&scopeType=` | — | 200 `ChatSessionDto[]` (targets `null`) | |
| GET | `/sessions/{id}/messages` | — | 200 `ChatMessageDto[]` (last 50, with `sources`) | |
| POST | `/sessions/{id}/messages` | `{ content }` | 200 `ChatMessageDto` (assistant, with `sources`) | 404, **409 empty scope** |
| GET | `/sessions/{id}/scope` | — | 200 `{ sessionId, declaredTargets, resolvedChunks, targets }` | 500 unknown session |

```json
// ChatMessageDto (assistant)
{ "id": "…", "role": "assistant", "content": "A Service selects pods by label [S1]…",
  "retrievedChunkIds": ["…"], "createdAt": "…",
  "sources": [{ "label": "S1", "chunkId": "…", "sourceId": "…", "sourceType": "document",
                "title": "k8s.pdf", "locator": "p.42", "headingPath": "Networking > Services", "score": 0.0328 }] }
```

## Indexing: `/api/indexing`

| Method | Route | Auth | Success |
|---|---|---|---|
| POST | `/reindex/{sourceType}/{sourceId}` | user (own sources) | 200 `{ queued: 0 \| 1 }` |
| POST | `/reindex` | **Admin** | 200 `{ queued: n }` (≤ 500 stale sources, all users) |

## AI settings: `/api/ai` (Admin)

| Method | Route | Body | Success | Errors |
|---|---|---|---|---|
| GET | `/settings` | — | 200 `AiSettingsDto` (keys masked) | 403 |
| PUT | `/settings` | `UpdateAiSettingsRequest` (`apiKey`: `null` keep / `""` clear) | 200 `AiSettingsDto` | 400, 403 |
| POST | `/test` | `TestAiRequest` (all-null = test saved) | 200 `AiTestReport` | 403 |

## Invitations: `/api/invites` (Admin)

| Method | Route | Auth | Request | Success | Errors |
|---|---|---|---|---|---|
| GET | `/` | Admin | – | **200** `InviteDto[]` | |
| POST | `/` | Admin | `{ email }` | **201** `{ invite, link }`. The link is shown only here | 400 already has an account |
| DELETE | `/{id}` | Admin | – | **204** | 404 |

## Development only

| Route | What |
|---|---|
| `/openapi/v1.json` | OpenAPI document (anonymous) |
| `/scalar` | Scalar API explorer (anonymous) |
