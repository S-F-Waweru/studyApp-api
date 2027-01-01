---
title: "Documents, scribbles & notes in the client"
description: "Uploads and in-browser previews, the Excalidraw web component with debounced autosave, the Tiptap Markdown note editor, and how each maps onto the backend indexing pipeline."
sidebar:
  order: 5
---

## Documents

### Upload

```ts
// document.service.ts
upload(scope: Scope, file: File) {
  const formData = new FormData();
  formData.append('scopeId', scope.scopeId);
  formData.append('scopeType', scope.scopeType);
  formData.append('file', file);
  return this.api.postForm<Document>(`${this.base}/upload`, formData);
}
```

The field names match the controller's `[FromForm] Guid scopeId, [FromForm] ScopeType scopeType,
IFormFile file` exactly. Model binding is by name.

The store prepends the returned `Document` (status `Pending`) and starts the
[polling watch](../stores/#polling-the-document-store). The panel shows `INDEX_STATUS_LABELS`:

| Server status | Label |
|---|---|
| `Pending` | Queued |
| `Extracting` | Extracting… |
| `Indexed` | Indexed |
| `Unchanged` | Up to date |
| `Skipped` | Nothing to index |
| `Failed` | Indexing failed (+ `extractionError`) |

### Preview: `DocumentViewerComponent`

```ts
protected readonly fileUrl = computed(() => this.documentService.getContentUrl(this.document().id));
// → http://localhost:5031/api/documents/{id}/content
protected readonly kind = computed<ViewerKind>(() => this.detectKind(this.document()));

constructor() {
  effect(() => {
    const kind = this.kind();
    const url = this.fileUrl();
    if (kind === 'text') this.http.get(url, { responseType: 'text' }).subscribe(t => this.textContent.set(t));
    if (kind === 'docx') this.http.get(url, { responseType: 'arraybuffer' }).subscribe(async buf => {
      const result = await mammoth.convertToHtml({ arrayBuffer: buf });       // Word → HTML in the browser
      this.htmlContent.set(result.value);
    });
    if (kind === 'xlsx') this.http.get(url, { responseType: 'arraybuffer' }).subscribe(buf => {
      const workbook = XLSX.read(buf, { type: 'array' });                      // Excel → HTML table
      this.htmlContent.set(XLSX.utils.sheet_to_html(workbook.Sheets[workbook.SheetNames[0]]));
    });
  });
}
```

| Kind | How it's shown | Fetch |
|---|---|---|
| PDF | `ngx-extended-pdf-viewer` | by URL |
| image | `<img [src]="fileUrl()">` | **by URL** |
| text / md | `<pre>` | `HttpClient` (text) |
| docx | mammoth → HTML → `[innerHTML]` (sanitised) | `HttpClient` (arraybuffer) |
| xlsx/csv | SheetJS → HTML table | `HttpClient` (arraybuffer) |
| other | download link | **by URL** |

`detectKind` prefers the stored MIME type and falls back to the extension.

:::caution[URL-based loads and authentication]
`<img src>`, `<a href>`, `window.open(url)` (citation clicks) and PDF viewers that take a URL make
the **browser** fetch the file, and the browser doesn't add an `Authorization` header. With the
API now requiring JWTs, those loads return 401. The `HttpClient` loads work once an interceptor
adds the token. The fix (fetch as a `Blob` through `HttpClient`, then
`URL.createObjectURL(blob)`) is shown in [Adding authentication](../adding-authentication/#step-6--files-images-and-pdfs).
:::

## Scribbles: Excalidraw as a web component

```ts
/**
 * The Excalidraw widget is an ~8 MB UMD bundle served from /public. …
 */
function loadExcalidrawWidget(): Promise<void> {
  // inject <script src="excalidraw-widget.js"> once; resolve when it loads
}

@Component({
  selector: 'app-scribble-panel',
  schemas: [CUSTOM_ELEMENTS_SCHEMA], // required — <excalidraw-widget> is not a known Angular element
  template: `
    <excalidraw-widget
      [attr.scene]="scribble.canvasData"
      (scenechange)="onSceneChange($event, scribble)"
    ></excalidraw-widget>`,
})
```

- Excalidraw is a **React** component. It's wrapped as a custom element (web component) bundled
  separately, and **lazy-loaded** with a `<script>` tag only when the panel opens, so the 8 MB
  bundle never lands in the main Angular bundle.
- `CUSTOM_ELEMENTS_SCHEMA` tells the Angular compiler to accept unknown elements.
- The scene JSON goes in as an attribute and comes back in a `CustomEvent<string>`.

### Debounced autosave

```ts
private readonly sceneChanges$ = new Subject<{ id: string; title: string; canvasData: string }>();

constructor() {
  // debounce autosave — Excalidraw fires onChange on every stroke; only persist after a pause
  this.sceneChanges$
    .pipe(debounceTime(800), takeUntilDestroyed())
    .subscribe(change => this.store.updateCanvas(change));
}

protected onSceneChange(event: Event, scribble: Scribble) {
  const canvasData = (event as CustomEvent<string>).detail;
  this.sceneChanges$.next({ id: scribble.id, title: scribble.title, canvasData });
}
```

- `debounceTime(800)` emits only after 800 ms without changes, so drawing a shape is one `PUT`,
  not hundreds.
- `takeUntilDestroyed()` unsubscribes automatically when the component is destroyed.

End to end, an autosave is: `PUT /api/scribbles/{id}` → `ScribbleUpdated` → the worker runs the
**cheap** canvas extraction to fingerprint → unchanged text? → skip. Moving shapes costs one
small DB write and zero AI calls.

## Notes: Tiptap with Markdown

The note editor uses **Tiptap 3** (a ProseMirror-based editor) with `tiptap-markdown`, so notes
are **stored as Markdown** (`Note.Content`). The backend indexes that text as-is (one block per note).
As noted in [Extraction](../../indexing/extraction/#notes), running it through the Markdown
reader would produce heading-aware chunks.

## Mapping to the backend pipeline

| Client action | Endpoint | Backend effect |
|---|---|---|
| Save note | `POST/PUT /api/notes` | `NoteCreated/Updated` → always re-embedded |
| Draw | `PUT /api/scribbles/{id}` (debounced) | `ScribbleUpdated` → fingerprint skip unless text/images changed |
| Upload | `POST /api/documents/upload` | `DocumentCreated` → extract, caption, chunk, embed. The client polls status |
| Reindex button | `POST /api/indexing/reindex/{type}/{id}` | `*Updated` event → no-op if fingerprint + version are unchanged |
| Delete | `DELETE …` | `*Deleted` → chunks removed |
