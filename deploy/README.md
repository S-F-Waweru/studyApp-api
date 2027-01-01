# Hosting StudyApp

One Linux server runs everything in Docker: Caddy (HTTPS and the Angular app), the API, Postgres
and Ollama. Only ports 80 and 443 are public.

## Before you start

- A Linux server with Docker and the Compose plugin. The chat model runs online, so no GPU is needed;
  the embedding model runs on the server's CPU.
- A domain whose DNS record points at the server.
- An SMTP account. Email confirmation is required for sign-in and for admin rights.
- A chat model: either an API key for an online service (Gemini, Groq, OpenRouter, OpenAI), or an ollama.com
  account with credits for the cloud model (`gemma4:31b-cloud`).

## First deployment

```bash
# both repositories side by side: studyApp-api/ and ng-study-app/
cd studyApp-api
cp deploy/.env.example deploy/.env      # then fill it in
alias studyapp='docker compose --env-file deploy/.env -f deploy/docker-compose.yml'

studyapp up -d --build
studyapp exec ollama ollama pull embeddinggemma:300m-qat-q4_0
# only for Ollama's cloud model; skip both lines when using an online service
studyapp exec ollama ollama signin      # open the printed link to connect your ollama.com account
studyapp exec ollama ollama pull gemma4:31b-cloud
```

Open the site, register with `ADMIN_EMAIL`, confirm the email, and sign in. AI settings appears in
the sidebar for the admin account; choose where the chat model runs, paste
the API key, press **Test**, then **Save**.

Everyone else needs an invitation: open **Invite people**, enter their email address and send them the link.
It works once, for that address, for 7 days. `ALLOW_REGISTRATION=false` closes sign-up completely.

## Updating

```bash
deploy/backup.sh          # migrations run on start, so take a backup first
git pull && git -C ../ng-study-app pull
studyapp up -d --build
```

## Backups

`deploy/backup.sh` writes the database and uploaded files to `deploy/backups/`. Copy them to another machine.

To restore (this replaces the current data):

```bash
studyapp stop api
studyapp exec -T db pg_restore -U postgres -d studyapp --clean --if-exists < deploy/backups/<time>/studyapp.dump
studyapp start api
studyapp exec -T api tar -C /app -xzf - < deploy/backups/<time>/files.tgz
```

## Troubleshooting

| Symptom | Check |
|---|---|
| No HTTPS certificate | DNS points at this server and ports 80/443 are open; `studyapp logs web` |
| No confirmation email | `studyapp logs api` for "Could not send the email"; check the SMTP values |
| Chat says the assistant is unavailable | `studyapp exec ollama ollama run gemma4:31b-cloud hi` shows sign-in or credit errors; for an online service, press **Test** in AI settings |
| Documents stay "Pending" | `embeddinggemma:300m-qat-q4_0` is pulled; `studyapp logs api` |
| A scan has wrong or missing text | Other languages: add `tesseract-ocr-<lang>` in the Dockerfile and set `Ocr__Languages`. Handwriting: set up an online reader in AI settings, then re-index |
| API never becomes healthy | `studyapp logs api`; a changed `POSTGRES_PASSWORD` does not update an existing database |
