#!/usr/bin/env bash
# Saves the database and uploaded files to deploy/backups/<timestamp>/.
# Copy the result off the server: a backup on the same disk does not survive losing the disk.
set -euo pipefail
cd "$(dirname "$0")"

compose=(docker compose --env-file .env -f docker-compose.yml)
target="backups/$(date -u +%Y%m%dT%H%M%SZ)"
umask 077
mkdir -p "$target"

"${compose[@]}" exec -T db pg_dump -U postgres -d studyapp --format=custom > "$target/studyapp.dump"
"${compose[@]}" exec -T api tar -C /app -czf - files > "$target/files.tgz"
echo "Saved deploy/$target"
