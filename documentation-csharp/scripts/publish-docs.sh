#!/usr/bin/env bash
# Builds the docs and uploads them to Docat.
#
#   ./scripts/publish-docs.sh [version]        (default version: 1.0)
#
# Credentials (HTTP Basic auth on the reverse proxy in front of Docat) are read from the
# environment or from documentation/.env (git-ignored):
#   DOCAT_USER=...
#   DOCAT_PASSWORD=...
# Optional:
#   DOCAT_URL=https://ai-docs.maon.co.ke   DOCAT_PROJECT=studyapp
set -euo pipefail

cd "$(dirname "$0")/.."

ENV_FILE=.env; [[ -f .env ]] || ENV_FILE=../documentation/.env
if [[ -f "$ENV_FILE" ]]; then
	# tolerate files saved by Windows editors: strip a UTF-8 BOM and CRLF line endings
	while IFS='=' read -r key value || [[ -n "$key" ]]; do
		key="${key#$'\xEF\xBB\xBF'}"
		key="${key//[$'\r\t ']/}"
		value="${value%$'\r'}"
		[[ -z "$key" || "$key" == \#* ]] && continue
		value="${value%\"}"; value="${value#\"}"   # optional surrounding quotes
		export "$key=$value"
	done < "$ENV_FILE"
fi

DOCAT_URL="${DOCAT_URL:-https://ai-docs.maon.co.ke}"
DOCAT_PROJECT="${DOCAT_PROJECT:-csharp-basics}"
VERSION="${1:-1.0}"

: "${DOCAT_USER:?Set DOCAT_USER (env or documentation/.env)}"
: "${DOCAT_PASSWORD:?Set DOCAT_PASSWORD (env or documentation/.env)}"

# Git Bash on Windows rewrites "/doc/..." env values into Windows paths; keep DOCS_BASE literal
export MSYS2_ENV_CONV_EXCL='DOCS_BASE'
export DOCS_BASE="/doc/${DOCAT_PROJECT}/${VERSION}/"

echo "==> Building with base ${DOCS_BASE}"
node scripts/quote-frontmatter.mjs
npx astro build
node scripts/check-links.mjs

echo "==> Packing dist/"
rm -f docs.zip
if command -v zip >/dev/null 2>&1; then
	(cd dist && zip -qr ../docs.zip .)
else
	# Git Bash on Windows ships without zip; PowerShell's Compress-Archive works instead
	powershell.exe -NoProfile -Command "Compress-Archive -Path 'dist\\*' -DestinationPath 'docs.zip' -Force"
fi

echo "==> Uploading ${DOCAT_PROJECT} ${VERSION} to ${DOCAT_URL}"
# re-uploading an existing version needs the old one removed first
curl -fsS -u "${DOCAT_USER}:${DOCAT_PASSWORD}" -X DELETE "${DOCAT_URL}/api/${DOCAT_PROJECT}/${VERSION}" >/dev/null 2>&1 || true
curl -fsS -u "${DOCAT_USER}:${DOCAT_PASSWORD}" -X POST -F "file=@docs.zip" "${DOCAT_URL}/api/${DOCAT_PROJECT}/${VERSION}"
echo
curl -fsS -u "${DOCAT_USER}:${DOCAT_PASSWORD}" -X PUT "${DOCAT_URL}/api/${DOCAT_PROJECT}/${VERSION}/tags/latest" >/dev/null || true

rm -f docs.zip
echo "==> Done: ${DOCAT_URL}/#/${DOCAT_PROJECT}/${VERSION}"
