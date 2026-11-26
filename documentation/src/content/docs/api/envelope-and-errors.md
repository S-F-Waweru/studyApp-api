---
title: "The response envelope & error handling"
description: "ApiResponse<T>, ApiControllerBase's Success/Fail helpers, the 204 rule, validation and 429 envelopes, the ResourceNotFound filter, and the exceptions to the envelope."
sidebar:
  order: 1
---

## One shape for every JSON response

```csharp
// StudyApp.Application/Common/ApiResponse.cs
public record ApiResponse<T>(bool IsSuccess, int StatusCode, T? Data, string? Message = null,
                             Dictionary<string, string[]>? Errors = null)
{
    public static ApiResponse<T> Success(T data, int statusCode = 200) => new(true, statusCode, data);

    public static ApiResponse<T> Fail(int statusCode, string message, Dictionary<string, string[]>? errors = null) =>
        new(false, statusCode, default, message, errors);
}
```

Serialised (camelCase):

```json
{ "isSuccess": true,  "statusCode": 200, "data": { "id": "…", "title": "Week 3" }, "message": null, "errors": null }
{ "isSuccess": false, "statusCode": 404, "data": null, "message": "Note not found", "errors": null }
{ "isSuccess": false, "statusCode": 400, "data": null, "message": "Validation failed",
  "errors": { "Title": ["The Title field is required."] } }
```

**Why an envelope?** The client can always read `message` for display and `errors` for
field-level validation, whatever went wrong, and `statusCode` is repeated in the body (handy
when a proxy rewrites status codes). The Angular `ApiService.unwrap` depends on this shape.

## `ApiControllerBase`

```csharp
[ApiController]
public abstract class ApiControllerBase : ControllerBase
{
    // 204 must have no body (the Angular contract says so, and Kestrel refuses to write one),
    // so it short-circuits to NoContent instead of wrapping the payload in the envelope
    protected IActionResult Success<T>(T data, int statusCode = 200) =>
        statusCode == StatusCodes.Status204NoContent
            ? NoContent()
            : StatusCode(statusCode, ApiResponse<T>.Success(data, statusCode));

    protected IActionResult Fail(int statusCode, string message) =>
        StatusCode(statusCode, ApiResponse<object>.Fail(statusCode, message));
}
```

Every controller inherits it:

```csharp
return result is null ? Fail(404, "Note not found") : Success(result);
return success ? Success<object?>(null, 204) : Fail(404, "Note not found");
Response.Headers.Location = Url.RouteUrl("GetNoteById", new { id = result.Id });
return Success(result, 201);
```

- **204 No Content** has no body by definition. The client must handle an empty response (the
  Angular `unwrap` returns `undefined` when there's no body).
- **201 Created** sets `Location` manually (the commented-out `CreatedAtRoute` would have
  bypassed the envelope).

## Every error path, and its shape

| Source | Status | Shape | Where |
|---|---|---|---|
| Controller `Fail(...)` | any | envelope | controllers |
| Model validation (bad JSON, missing field) | 400 | envelope with `errors` | `InvalidModelStateResponseFactory` in `Program.cs` |
| Rate limit | 429 | envelope | `RateLimiterOptions.OnRejected` |
| `ResourceNotFoundException` from any service | 404 | envelope | `ResourceNotFoundExceptionFilter` |
| Missing/invalid token | 401 | **empty body** | JWT bearer challenge |
| Valid token, wrong role | 403 | **empty body** | authorization |
| Unhandled exception, Production | 500 | **`application/problem+json`** `{ title, status }` | `UseExceptionHandler` |
| Unhandled exception, Development | 500 | developer exception page (HTML/text) | default |
| `GET /api/documents/{id}/content` success | 200 | **raw file** | deliberate |

The client copes with the non-envelope cases (`handleError` falls back to `error.message`), but
the 401/403/500 bodies are the places to tighten if you want a 100% uniform contract.

## `ResourceNotFoundExceptionFilter`

```csharp
// Services throw ResourceNotFoundException when a request references something the caller
// cannot see (missing or owned by someone else). One place turns that into the standard 404
// envelope, so controllers don't each need a try/catch.
public sealed class ResourceNotFoundExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not ResourceNotFoundException ex) return;

        context.Result = new NotFoundObjectResult(ApiResponse<object>.Fail(404, ex.Message));
        context.ExceptionHandled = true;
    }
}
```

An **MVC exception filter**, registered globally (`options.Filters.Add<...>()`). It runs for
exceptions thrown by actions (and the services they call), converts only this exception type,
and lets everything else propagate. `ExceptionHandled = true` stops further processing.

Thrown by `ScopeResolver.EnsureScopeAccessibleAsync` (creating a note, scribble or document in a
scope you don't own) and `FolderService.CreateAsync` (foreign workspace or parent).

## Exceptions as control flow: the current convention

Services signal expected failures in three ways:

| Signal | Meaning | Mapped to |
|---|---|---|
| return `null` / `false` | not found | 404 by the controller |
| `ResourceNotFoundException` | not found / not yours (scope checks) | 404 by the filter |
| `InvalidOperationException` | **everything else**: validation, duplicates, provider failures | 400 or 404, chosen **per controller** |
| `ScopeUnavailableException` | chat scope empty | 409 |

:::caution[Overloaded `InvalidOperationException`]
`ChatController.SendMessage` maps every `InvalidOperationException` to **404**, but that exception
also carries "embedding endpoint unreachable" and "connection already open". A small set of
specific exceptions (`ValidationException` → 400, `DependencyUnavailableException` → 503) handled
by one global filter, like `ResourceNotFoundException` already is, would remove the per-controller
`try/catch` and the misleading status codes.
:::
