---
title: "Running the whole system locally"
description: "From a clean machine to a working chat: Postgres + pgvector, Ollama models, the API (dotnet or Docker), first user and admin, AI settings, and the Angular client."
sidebar:
  order: 1
---

## 1. Prerequisites

| Tool | Check |
|---|---|
| .NET 10 SDK | `dotnet --version` |
| Docker Desktop | `docker version` |
| Ollama | `ollama --version` (or use the compose `ollama` profile) |
| Tesseract (optional, for scanned PDFs) | `tesseract --version`. Windows: `winget install UB-Mannheim.TesseractOCR` |
| Node 22+ | `node -v` (for the Angular client) |

## 2. Models

```bash
ollama pull embeddinggemma:300m-qat-q4_0 # embeddings — must be 768-dim
ollama pull llama3.2              # or any chat model; the default config names gemma4:31b-cloud
ollama pull llama3.2-vision       # optional: describes diagrams
```

## 3. Database

```bash
cd studyApp-api
docker compose up -d db           # Postgres 17 + pgvector on localhost:5433
```

## 4a. API with `dotnet run` (best for debugging)

```bash
# once: a signing key so tokens survive restarts (optional in Development)
dotnet user-secrets set "Jwt:SigningKey" "$(openssl rand -base64 48)" --project StudyApp.Api
# once: make yourself admin (after you confirm your email)
dotnet user-secrets set "Auth:AdminEmails:0" "you@example.com" --project StudyApp.Api

# migrations are NOT applied automatically with dotnet run
dotnet ef database update --project StudyApp.Infrastructure --startup-project StudyApp.Api

dotnet run --project StudyApp.Api            # http://localhost:5031, docs at /scalar
```

## 4b. API with Docker

```bash
# .env (git-ignored) next to docker-compose.yml
JWT_SIGNING_KEY=<48+ random characters>
ADMIN_EMAIL=you@example.com
# SMTP_HOST=localhost      # optional; otherwise emails are logged

docker compose up --build             # api on http://localhost:5031, migrates on boot
```

The container reaches Ollama on the host through `host.docker.internal:11434`
(`extra_hosts: host-gateway` makes that work on Linux too). To run Ollama in Docker instead:
`docker compose --profile ollama up -d`, then point the AI settings at `http://ollama:11434`.

## 5. First user, confirmation and admin

Sign-up is invite-only, so register with the address you put in `Auth:AdminEmails`. It needs no invitation.

```bash
curl -s -X POST localhost:5031/api/auth/register -H "Content-Type: application/json" \
  -d '{"email":"you@example.com","password":"CorrectHorse42","displayName":"You"}'
```

No SMTP is configured, so the confirmation email is **logged** (Development only). Find the link
in the API console or `docker logs studyapp-api`:

```text
Email (not sent, no SMTP configured) to you@example.com: Confirm your StudyApp email
<p>… <a href="http://localhost:4200/confirm-email?userId=…&amp;token=…">Confirm email</a></p>
```

Until the client has a confirm route, call the API directly with those two values:

```bash
curl -s -X POST localhost:5031/api/auth/confirm-email -H "Content-Type: application/json" \
  -d '{"userId":"<userId>","token":"<token>"}'
```

Then **log in again**. The admin role is synced at login, for confirmed emails listed in
`Auth:AdminEmails`.

## 6. AI settings

```bash
TOKEN=$(curl -s -X POST localhost:5031/api/auth/login -H "Content-Type: application/json" \
  -d '{"email":"you@example.com","password":"CorrectHorse42"}' | jq -r .data.accessToken)

curl -s -X POST localhost:5031/api/ai/test -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" -d '{}' | jq .data         # test saved/default settings

curl -s -X PUT localhost:5031/api/ai/settings -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" -d '{
  "chatProvider":"Ollama","chatBaseUrl":"http://localhost:11434","chatModel":"llama3.2","chatApiKey":null,
  "embeddingProvider":"Ollama","embeddingBaseUrl":"http://localhost:11434","embeddingModel":"embeddinggemma:300m-qat-q4_0","embeddingApiKey":null }'
```

(In Docker, the base URL is `http://host.docker.internal:11434`.)

## 7. The Angular client

```bash
cd ../ng-study-app
npm install
npm start                          # http://localhost:4200
```

The client needs [authentication](../../angular/adding-authentication/) before it can talk to
the current API.

## 8. Smoke test the RAG path

```bash
WS=$(curl -s -X POST localhost:5031/api/workspaces -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"Kubernetes"}' | jq -r .data.id)

curl -s -X POST localhost:5031/api/notes -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d "{\"scopeId\":\"$WS\",\"scopeType\":\"Workspace\",\"title\":\"Services\",\"content\":\"A Service selects pods by label and exposes them on a stable virtual IP. kube-proxy programs iptables rules.\"}"

CHAT=$(curl -s -X POST localhost:5031/api/chat/sessions -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d "{\"title\":\"test\",\"targets\":[{\"targetType\":\"Workspace\",\"targetId\":\"$WS\",\"includeLinked\":false,\"includeAncestors\":false}]}" | jq -r .data.id)

sleep 3   # let the worker embed the note
curl -s -X POST localhost:5031/api/chat/sessions/$CHAT/messages -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" -d '{"content":"How does a Service find its pods?"}' | jq '.data | {content, sources}'
```

You should get an answer citing `[S1]` with `sources[0].title == "Services"`.

## Troubleshooting

| Symptom | Likely cause |
|---|---|
| Every request 401 after an API restart | Development generated a new JWT key. Set `Jwt:SigningKey` or log in again |
| `Jwt:SigningKey is required outside Development` at boot | Set `Jwt__SigningKey` / `JWT_SIGNING_KEY` |
| Chat answer is `(Assistant unavailable: …)` | Chat model URL or name is wrong, or the model isn't pulled. Use `POST /api/ai/test` |
| Send returns 404 "…dimensions…" | Embedding model isn't 768-dim |
| Send returns 409 | The chat's targets were deleted or aren't yours |
| Answer says "no relevant context" | Content not indexed yet (check document `indexStatus`), or `MinScore` too high for your embedding model |
| Document stuck in `Extracting` | Embedding or extraction threw. Check the API logs for "Failed processing event" |
| 429 on login | 10/min/IP (60 in compose). Wait a minute |
