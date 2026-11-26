# StudyApp documentation

Astro Starlight site that explains StudyApp end to end — AI theory, every important class
and function, the Angular integration, and standalone labs. Published to Docat at
<https://ai-docs.maon.co.ke/#/studyapp/latest>.

```bash
npm install
npm run dev        # http://localhost:4321
npm run build      # static site in dist/
npm run check      # verify every internal link and #anchor in dist/
npm run publish    # build with the Docat base path, zip, upload (see below)
```

## Publishing

`scripts/publish-docs.sh [version]` (default `1.0`) builds with `DOCS_BASE=/doc/studyapp/<version>/`,
checks links, zips `dist/` and uploads it to Docat, then tags it `latest`.

Upload goes through HTTP Basic auth on the reverse proxy. Put the credentials in
`documentation/.env` (git-ignored):

```bash
DOCAT_USER=...
DOCAT_PASSWORD=...
# optional: DOCAT_URL=https://ai-docs.maon.co.ke  DOCAT_PROJECT=studyapp
```

## Writing

- Pages live in `src/content/docs/<section>/`; the sidebar is generated per section and ordered
  by `sidebar.order` in each page's frontmatter.
- Links between pages **must be relative** (`../../retrieval/scope-resolver/`) so they work under
  Docat's `/doc/<project>/<version>/` base path. `npm run check` catches mistakes.
- Diagrams: fenced ```` ```mermaid ```` blocks (rendered by `astro-mermaid`).
- Code is quoted from the repository; when the code changes, update the page that quotes it.
