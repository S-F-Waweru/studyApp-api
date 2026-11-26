---
title: "ApiService: consuming the envelope"
description: "The single HTTP gateway of the Angular app — unwrapping ApiResponse<T>, normalising every failure into ApiError, timeouts for slow AI calls, multipart uploads — line by line."
sidebar:
  order: 2
---

`ng-study-app/src/app/core/services/api.service.ts` is the client-side counterpart of
[the envelope](../../api/envelope-and-errors/). Every feature service goes through it.

## The model

```ts
// core/models/api-responce.models.ts
export interface ApiResponse<T> {
  isSuccess: boolean;
  statusCode: number;
  data: T | null;
  message: string | null;
  errors: Record<string, string[]> | null;
}
```

This mirrors `ApiResponse<T>` in C# (camelCased by ASP.NET's JSON serializer).

## `ApiError`: one error type for the whole app

```ts
export class ApiError extends Error {
  constructor(
    readonly statusCode: number,
    message: string,
    readonly errors?: Record<string, string[]> | null,
  ) {
    super(message);
    this.name = 'ApiError';
  }
}
```

Callers can branch on `statusCode` (e.g. **409** → "chat scope emptied") without matching
strings, and read `errors` for field-level validation messages. TypeScript **parameter
properties** (`readonly statusCode: number` in the constructor) declare and assign the field in
one go.

## The verbs

```ts
@Injectable({ providedIn: 'root' })
export class ApiService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = environment.apiUrl;          // http://localhost:5031/api

  get<T>(path: string, params?: Record<string, string>): Observable<T> {
    return this.http
      .get<ApiResponse<T>>(`${this.baseUrl}${path}`, { params })
      .pipe(map(res => this.unwrap(res)), catchError(err => this.handleError(err)));
  }

  post<T>(path: string, body: unknown, options?: ApiRequestOptions): Observable<T> {
    return this.withTimeout(
      this.http
        .post<ApiResponse<T>>(`${this.baseUrl}${path}`, body)
        .pipe(map(res => this.unwrap(res)), catchError(err => this.handleError(err))),
      options?.timeoutMs,
    );
  }

  // put<T> — same as post; delete<T> — same as get

  // multipart form-data upload — Document module needs this, distinct from the JSON methods above
  postForm<T>(path: string, formData: FormData): Observable<T> {
    return this.http
      .post<ApiResponse<T>>(`${this.baseUrl}${path}`, formData)
      .pipe(map(res => this.unwrap(res)), catchError(err => this.handleError(err)));
  }
```

- `HttpClient.get<ApiResponse<T>>` types the **raw** body. `map(unwrap)` turns it into `T`.
  Callers never see the envelope.
- `{ params }` becomes the query string (`?scopeId=…&scopeType=Folder`).
- For `FormData`, `HttpClient` sets `multipart/form-data` with the boundary automatically. Never
  set `Content-Type` yourself for uploads.
- Observables are **cold**: nothing is sent until something subscribes (the store's `rxMethod`).

## `unwrap`

```ts
private unwrap<T>(response: ApiResponse<T>): T {
  if (!response) {
    return undefined as T; // 204 No Content — no body to unwrap
  }
  if (!response.isSuccess) {
    throw new ApiError(response.statusCode, response.message ?? 'Request failed', response.errors);
  }
  return response.data as T;
}
```

1. **204** → `HttpClient` gives `null`, so return `undefined`. That's why update/delete methods are
   typed `Observable<void>`.
2. An envelope with `isSuccess: false` **on a 2xx** becomes an `ApiError`. (The backend always
   pairs `isSuccess: false` with a 4xx/5xx, so this is defensive.)
3. Otherwise return `data`.

Throwing inside `map` turns into an **error notification** on the observable, which `catchError`
then sees.

## `handleError`

```ts
private handleError(error: unknown) {
  // an ApiError thrown by unwrap() must not be re-wrapped
  if (error instanceof ApiError) {
    return throwError(() => error);
  }
  if (error instanceof HttpErrorResponse) {
    // backend validation/error responses still arrive as ApiResponse<T> in the body even on non-2xx status
    const body = error.error as ApiResponse<unknown> | undefined;
    const message = body?.message ?? error.message ?? 'Unexpected network error';
    return throwError(() => new ApiError(error.status, message, body?.errors));
  }
  return throwError(() => (error instanceof Error ? error : new Error('Unexpected network error')));
}
```

For non-2xx responses `HttpClient` throws an `HttpErrorResponse` whose `.error` is the parsed
body: the envelope for 400/404/409/429. Its `message` is preferred. For non-envelope bodies (401
empty, 500 problem+json), `body?.message` is `undefined`, so it falls back to Angular's generic
`error.message` ("Http failure response for …: 401 Unauthorized"). `status === 0` means the
network failed (API down, CORS rejection).

## Timeouts for AI calls

```ts
private withTimeout<T>(request$: Observable<T>, timeoutMs?: number): Observable<T> {
  if (!timeoutMs) return request$;

  return request$.pipe(
    timeout(timeoutMs),
    catchError((error: unknown) => {
      if (error instanceof TimeoutError) {
        return throwError(() => new Error(`Request timed out after ${Math.round(timeoutMs / 1000)}s`));
      }
      return throwError(() => error);
    }),
  );
}
```

`HttpClient` has no default timeout. RxJS `timeout()` errors if no value arrives in time (and
unsubscribing aborts the HTTP request). Used with:

| Call | Timeout | Why |
|---|---|---|
| `ChatService.sendMessage` | 300 s | Matches the backend's 5-minute `ai-chat` `HttpClient` timeout. A cold local model can be slow |
| `AiSettingsService.testConnection` | 120 s | Probing a provider can load a model |

## A feature service is a thin layer over this

```ts
@Injectable({ providedIn: 'root' })
export class NoteService {
  private readonly api = inject(ApiService);
  private readonly base = '/notes';

  getByScope(scope: Scope) { return this.api.get<Note[]>(this.base, scopeToParams(scope)); }
  getById(id: string)      { return this.api.get<Note>(`${this.base}/${id}`); }
  create(request: CreateNoteRequest)           { return this.api.post<Note>(this.base, request); }
  update(id: string, request: UpdateNoteRequest) { return this.api.put<void>(`${this.base}/${id}`, request); }
  delete(id: string)       { return this.api.delete<void>(`${this.base}/${id}`); }
}
```

One method per endpoint, typed with the model interfaces. No state and no error handling.
