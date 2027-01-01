---
title: "Program.cs, line by line"
description: "The composition root walked through in order: telemetry, CORS, persistence, JWT and Identity, rate limiting, the event channel, extraction, AI providers, retrieval, validation, and the middleware pipeline."
sidebar:
  order: 6
---

`StudyApp.Api/Program.cs` (366 lines) is the **only** file that knows every concrete type.
It has two halves:

1. **Service registration** (`builder.Services...`): what can be injected, and with which
   lifetime.
2. **The request pipeline** (`app.Use...`, `app.Map...`): what happens to every request,
   in order.

```mermaid
flowchart TD
    A["WebApplication.CreateBuilder(args)"] --> B["OpenTelemetry: traces, metrics, logs"]
    B --> C["CORS policy AllowAngular"]
    C --> D["Repositories + CRUD services"]
    D --> E["AppDbContext (Npgsql + pgvector)"]
    E --> F["JWT key check → Identity → JWT bearer"]
    F --> G["Rate limiter (login, account)"]
    G --> H["Fallback authorization policy"]
    H --> I["Auth services, ICurrentUser, email sender, forwarded headers"]
    I --> J["Channel&lt;DomainEvent&gt; + worker"]
    J --> K["File storage + extractors"]
    K --> L["AI settings, named HttpClients, 6 providers, configured services"]
    L --> M["Documents, vectors, scope, chat, retrieval"]
    M --> N["Validation envelope, controllers, OpenAPI"]
    N --> O["builder.Build()"]
    O --> P["optional MigrateAsync"]
    P --> Q["Pipeline: ForwardedHeaders → CORS → AuthN → AuthZ → RateLimiter → (dev docs) → ExceptionHandler → Controllers"]
```

## 1. The builder

```csharp
var builder = WebApplication.CreateBuilder(args);
```

Creates the host with default configuration sources (`appsettings.json`,
`appsettings.{Environment}.json`, user secrets in Development, environment variables,
command line), logging and the DI container.

## 2. OpenTelemetry

```csharp
var otelEndpoint = builder.Configuration["Otel:Endpoint"] ?? "http://localhost:4317";
const string serviceName = "studyapp-api";

builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService(serviceName))
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation()        // one span per HTTP request
        .AddHttpClientInstrumentation()        // spans for outgoing calls: Ollama/OpenAI!
        .AddEntityFrameworkCoreInstrumentation()
        .AddNpgsql()                           // spans per SQL command
        .AddOtlpExporter(otlp => otlp.Endpoint = new Uri(otelEndpoint)))
        .WithMetrics(metrics => metrics
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddRuntimeInstrumentation()           // GC, thread pool, allocations
        .AddOtlpExporter(otlp => otlp.Endpoint = new Uri(otelEndpoint)));

builder.Logging.AddOpenTelemetry(logging =>
{
    logging.IncludeFormattedMessage = true;
    logging.IncludeScopes = true;
    logging.AddOtlpExporter(otlp => otlp.Endpoint = new Uri(otelEndpoint));
});
```

- **Traces** show one chat request as a tree: HTTP request → SQL queries → the HTTP call to
  the embedding model → the vector search → the HTTP call to the chat model. That's the
  fastest way to see *where* a slow answer spends its time.
- `4317` is the OTLP **gRPC** port. If no collector is listening, exports fail quietly in
  the background, and the API is unaffected.

More in [Observability](../../operations/observability/).

## 3. CORS

```csharp
builder.Services.AddCors(options => {
    options.AddPolicy("AllowAngular", policy =>
    {
        policy
        .WithOrigins("http://localhost:4200")
        .AllowAnyHeader()
        .AllowAnyMethod();
    });
});
```

Browsers block cross-origin requests unless the server allows the origin. The Angular dev
server (`:4200`) calls the API (`:5031`), so that origin is allowed. `AllowAnyHeader` is what
lets the browser send `Authorization: Bearer …`. The origin is hard-coded: a deployed
frontend needs it moved to configuration.

## 4. Repositories and CRUD services (scoped)

```csharp
builder.Services.AddScoped<IWorkrepository, WorkspaceRepository>();
builder.Services.AddScoped<IWorkSpaceService, WorkspaceService>();
builder.Services.AddScoped<IFolderRepository, FolderRepository>();
builder.Services.AddScoped<IFolderService, FolderService>();
builder.Services.AddScoped<INoteRepository, NoteRepository>();
builder.Services.AddScoped<INoteService, NoteService>();
builder.Services.AddScoped<IScribbleRepository, ScribbleRepository>();
builder.Services.AddScoped<INoteScribbleLinkRepository, NoteScribbleLinkRepository>();
builder.Services.AddScoped<IScribbleService, ScribbleService>();
```

All **scoped**: they depend on `AppDbContext`, which is scoped (one per request). Names like
`IWorkrepository` and `IWorkSpaceService` are historical spellings and work as-is.

## 5. The database context

```csharp
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Default"), o => o.UseVector()));
```

- `GetConnectionString("Default")` reads `ConnectionStrings:Default`
  (`Host=localhost;Port=5433;...` locally, `Host=db;Port=5432` in Docker).
- `o.UseVector()` registers the pgvector type mapping and the `CosineDistance` translation.
  Without it, the `Vector` property fails at model-building time.
- `AddDbContext` registers the context as **scoped**.

## 6. The JWT signing key, checked before anything uses it

```csharp
var jwt = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();

if (string.IsNullOrWhiteSpace(jwt.SigningKey))
{
    if (!builder.Environment.IsDevelopment())
        throw new InvalidOperationException(
            "Jwt:SigningKey is required outside Development. Set Jwt__SigningKey or use user-secrets.");

    jwt.SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
    Console.WriteLine("JWT: no Jwt:SigningKey configured — generated an ephemeral development key.");
}

if (Encoding.UTF8.GetByteCount(jwt.SigningKey) < 32)
    throw new InvalidOperationException("Jwt:SigningKey must be at least 32 bytes.");

builder.Services.AddSingleton(jwt);
```

Line by line:

1. Bind the `Jwt` section (`Issuer`, `Audience`, `SigningKey`, `AccessTokenMinutes`) into a
   `JwtOptions` instance.
2. **No key in production → crash at startup.** Failing loudly at boot beats issuing tokens
   with an empty or guessable key.
3. **No key in Development → generate a random 48-byte key.** Convenient, but every restart
   invalidates all access tokens. (Refresh tokens are stored in the DB and keep working, so
   the client can recover by refreshing.)
4. HMAC-SHA256 needs a key of **at least 256 bits (32 bytes)**. A shorter key is rejected
   here, at boot, rather than on the first login.
5. The **same instance** is registered as a singleton, so `TokenService` (which signs) and
   the JWT validator below (which verifies) provably use the same bytes.

## 7. Identity

```csharp
builder.Services.AddIdentityCore<AppUser>(IdentitySetup.ConfigureOptions)
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();
```

- `AddIdentityCore` (not `AddIdentity`) registers `UserManager`, password hashing and
  validators **without** cookie authentication. The API uses JWTs, not cookies.
- `IdentitySetup.ConfigureOptions` holds the password and lockout policy (shared with the
  tests): minimum 10 characters, digit + upper + lower, 5 failures lock the account for
  15 minutes.
- `AddRoles<IdentityRole<Guid>>()` adds `RoleManager` and role storage (for `Admin`).
- `AddEntityFrameworkStores<AppDbContext>()` stores users in the `AspNet*` tables of the same
  database (`AppDbContext` inherits `IdentityDbContext`).
- `AddDefaultTokenProviders()` enables the email-confirmation and password-reset token
  generators.

## 8. JWT bearer authentication

```csharp
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,          ValidAudience = jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,
            NameClaimType = "sub",
            RoleClaimType = TokenService.RoleClaim
        };
    });
```

| Setting | Why |
|---|---|
| `MapInboundClaims = false` | By default the handler renames `sub` to the long `http://schemas.xmlsoap.org/.../nameidentifier` URI. Turning that off keeps claims as written, so `HttpContextCurrentUser` reads `"sub"` |
| `ValidateIssuer/Audience` | Reject tokens minted for another app (`studyapp-api` → `studyapp-angular`) |
| `ValidateIssuerSigningKey` + key | Verify the HMAC signature with the shared key |
| `ValidateLifetime` + `ClockSkew = Zero` | Expired means expired. The default skew is **5 minutes**, which would quietly stretch a 15-minute token to 20 |
| `NameClaimType = "sub"`, `RoleClaimType = "role"` | With claim mapping off, tell ASP.NET which claims hold the name and the roles, otherwise `[Authorize(Roles = "Admin")]` never matches |

## 9. Rate limiting

```csharp
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests; // the default is 503

    options.AddPolicy(RateLimitPolicies.Login, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = builder.Configuration.GetValue("RateLimit:LoginPerMinute", 10),
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    options.AddPolicy(RateLimitPolicies.Account, context => /* same, AccountPerMinute default 5 */);

    options.OnRejected = async (context, ct) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await context.HttpContext.Response.WriteAsJsonAsync(
            ApiResponse<object>.Fail(429, "Too many attempts. Try again in a minute."), ct);
    };
});
```

- **Partitioned by client IP**: each IP gets its own fixed one-minute window.
- `QueueLimit = 0`: excess requests are rejected immediately rather than queued.
- **`OnRejected` writes the standard envelope**, so the client parses a 429 like any other
  error.
- Policies are attached per endpoint with `[EnableRateLimiting(RateLimitPolicies.Login)]`.

Details in [Rate limiting & proxies](../../auth/rate-limiting-and-proxies/).

## 10. Authorization: secure by default

```csharp
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});
```

The **fallback policy** applies to every endpoint that has no `[Authorize]` or
`[AllowAnonymous]` of its own. A new controller is protected automatically. Forgetting an
attribute fails *closed*, never open.

## 11. Auth services, current user, email

```csharp
builder.Services.AddScoped<ITokenService, TokenService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();
builder.Services.AddScoped<IOwnershipFilterBypass, OwnershipFilterBypass>();

builder.Services.AddSingleton(builder.Configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions());

var emailOptions = builder.Configuration.GetSection(EmailOptions.SectionName).Get<EmailOptions>() ?? new EmailOptions();
if (string.IsNullOrWhiteSpace(emailOptions.Host))
    builder.Services.AddSingleton<IEmailSender, LoggingEmailSender>();
else
{
    builder.Services.AddSingleton(emailOptions);
    builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
}
```

- `AddHttpContextAccessor()` makes `IHttpContextAccessor` injectable.
  `HttpContextCurrentUser` uses it to read the `sub` claim, and to report
  `IsSystemContext = true` when there is no HTTP request at all (the worker).
- The email sender is chosen **at startup** from config: real SMTP if `Email:Host` is set,
  otherwise a logger.

## 12. Forwarded headers (behind a reverse proxy)

```csharp
var knownProxies = builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [];
var knownNetworks = builder.Configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [];
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    if (knownProxies.Length == 0 && knownNetworks.Length == 0) return;

    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (var proxy in knownProxies) options.KnownProxies.Add(IPAddress.Parse(proxy));
    foreach (var network in knownNetworks) options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
});
```

Behind nginx or Traefik, every request arrives from the proxy's IP, which puts every user
in one rate-limit bucket. `X-Forwarded-For` carries the real client IP, but anyone can send
that header. So it's trusted **only** when the immediate peer is a listed proxy or network.
With nothing configured, the header is ignored.

## 13. The event channel and the worker

```csharp
builder.Services.AddSingleton(Channel.CreateBounded<DomainEvent>(new BoundedChannelOptions(10_000)
{
    FullMode = BoundedChannelFullMode.DropOldest,
    SingleReader = true
}));
builder.Services.AddSingleton<IEventPublisher, ChannelEventPublisher>();
builder.Services.AddHostedService<EventProcessingWorker>();
```

- **Bounded** at 10,000 events, so a burst of scribble autosaves can't exhaust memory.
- **`DropOldest`** when full: the newest event wins. That's usually right for "re-index this
  source", because a later event supersedes an earlier one. It's *not* safe for
  `*Deleted` events. See [Events & channels](../../indexing/events-and-channels/).
- **`SingleReader = true`**: one worker consumes, which lets the channel use a faster
  implementation.
- `AddHostedService<EventProcessingWorker>()` starts the worker with the app and stops it at
  shutdown.

## 14. File storage and extraction

```csharp
builder.Services.AddSingleton<IFileStorage>(_ =>
    new LocalFileStorage(Path.Combine(builder.Environment.ContentRootPath, "files")));

builder.Services.AddScoped<ITextExtractor, TextExtractor>();       // uses AppDbContext → scoped
builder.Services.AddScoped<IDocumentChunker, DocumentChunker>();
builder.Services.AddSingleton<PdfTextExtractor>();                 // pure functions → singleton
builder.Services.AddSingleton<OpenXmlTextExtractor>();
builder.Services.AddSingleton<SpreadsheetTextExtractor>();
builder.Services.AddSingleton<MarkdownTextExtractor>();
builder.Services.AddSingleton<ScribbleCanvasExtractor>();
builder.Services.AddScoped<IImageCaptioner, ImageCaptioner>();     // reads settings → scoped
```

The format readers are registered as **concrete classes** (no interface) because only
`TextExtractor` uses them. A factory lambda (`_ => new LocalFileStorage(...)`) is used
because the constructor takes a string the container can't resolve on its own.

## 15. AI settings, HTTP clients and providers

```csharp
builder.Services.AddSingleton(builder.Configuration.GetSection("Ai").Get<AiDefaults>() ?? new AiDefaults());
builder.Services.AddScoped<IAiSettingsRepository, AiSettingsRepository>();
builder.Services.AddScoped<IAiSettingsService, AiSettingsService>();
builder.Services.AddScoped<IAiConnectionTester, AiConnectionTester>();

builder.Services.AddHttpClient("ai-chat", client => client.Timeout = TimeSpan.FromMinutes(5));
builder.Services.AddHttpClient("ai-embeddings", client => client.Timeout = TimeSpan.FromMinutes(2));

builder.Services.AddSingleton<IChatProvider, OllamaChatProvider>();
builder.Services.AddSingleton<IChatProvider, OpenAiCompatibleChatProvider>();
builder.Services.AddSingleton<IEmbeddingProvider, OllamaEmbeddingProvider>();
builder.Services.AddSingleton<IEmbeddingProvider, OpenAiCompatibleEmbeddingProvider>();
builder.Services.AddSingleton<IVisionProvider, OllamaVisionProvider>();
builder.Services.AddSingleton<IVisionProvider, OpenAiCompatibleVisionProvider>();

builder.Services.AddScoped<IEmbeddingService, ConfiguredEmbeddingService>();
```

- `AiDefaults` binds the `Ai` config section (and `Ai__*` env vars). These values only
  **seed** the settings until an admin saves them; after that the DB row wins.
- Two **named** HTTP clients differ only by timeout: chat replies can take minutes on a big
  local model, while embeddings should be fast.
- **Six providers, two per role**, registered under the same interface. The configured
  service picks one per call by `ProviderType`. That's how switching from Ollama to OpenAI
  works without a restart.

[Chapter 3](../../ai-providers/overview/) explains every class here.

## 16. Documents, vectors, scope, chat, retrieval

```csharp
builder.Services.AddScoped<IDocumentRepository, DocumentRepository>();
builder.Services.AddScoped<IVectorChunkRepository, VectorChunkRepository>();
builder.Services.AddScoped<IDocumentService, DocumentService>();

builder.Services.AddScoped<IScopeResolver, ScopeResolver>();
builder.Services.AddScoped<IChatSessionRepository, ChatSessionRepository>();
builder.Services.AddScoped<IChatMessageRepository, ChatMessageRepository>();
builder.Services.AddScoped<IChatService, ChatService>();
builder.Services.AddScoped<ISystemPromptBuilder, SystemPromptBuilder>();
builder.Services.AddScoped<IChatLlmService, ConfiguredChatLlmService>();
builder.Services.AddScoped<ISourceIndexStatusRepository, SourceIndexStatusRepository>();
builder.Services.AddScoped<StudyApp.Application.Indexing.IIndexReindexService, IndexReindexService>();

builder.Services.AddSingleton(builder.Configuration.GetSection("Retrieval").Get<RetrievalOptions>() ?? new RetrievalOptions());
builder.Services.AddScoped<IRetrievalService, RetrievalService>();
```

`RetrievalOptions` binds an optional `Retrieval` section. None exists in `appsettings.json`,
so the C# defaults apply (`MinScore 0.30`, `FinalCount 8`, …). Override them with
environment variables such as `Retrieval__MinScore=0.6`.

## 17. Validation errors in the envelope

```csharp
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = context =>
    {
        var errors = context.ModelState
            .Where(e => e.Value?.Errors.Count > 0)
            .ToDictionary(e => e.Key, e => e.Value!.Errors.Select(x => x.ErrorMessage).ToArray());

        var response = ApiResponse<object>.Fail(400, "Validation failed", errors);
        return new BadRequestObjectResult(response);
    };
});
```

`[ApiController]` automatically returns 400 when model binding fails (malformed JSON, a
missing required field, a non-GUID route value). By default that body is a
`ValidationProblemDetails`. This factory replaces it with the **standard envelope**, with
`errors` keyed by field name, so the Angular client handles one error shape.

## 18. Controllers, JSON and OpenAPI

```csharp
builder.Services.AddControllers(options => options.Filters.Add<ResourceNotFoundExceptionFilter>())
    .AddJsonOptions(options =>
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi();
```

- The global exception filter turns `ResourceNotFoundException` into a 404 envelope.
- `JsonStringEnumConverter`: enums travel as `"Folder"`, not `1`.
- `AddOpenApi()` generates `/openapi/v1.json`. Scalar renders it.

## 19. Build and (optionally) migrate

```csharp
var app = builder.Build();

if (builder.Configuration.GetValue("Db:MigrateOnStartup", false))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}
```

`Build()` freezes the container. Migrations run **only** when `Db:MigrateOnStartup=true`
(docker-compose sets it). A scope is created manually because `AppDbContext` is scoped and
there's no request yet. Since there's no `HttpContext`, `ICurrentUser.IsSystemContext` is true
and ownership filters are off, which is right for schema work.

## 20. The middleware pipeline

```csharp
app.UseForwardedHeaders();     // 1. fix RemoteIpAddress / scheme first
app.UseCors("AllowAngular");   // 2. answer preflights, add CORS headers
app.UseAuthentication();       // 3. Bearer token → HttpContext.User
app.UseAuthorization();        // 4. [Authorize] / fallback policy decisions
app.UseRateLimiter();          // 5. [EnableRateLimiting] policies

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.MapScalarApiReference().AllowAnonymous();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler(errorApp => { /* 500 problem+json */ });
}

app.MapControllers();
app.Run();
```

Order matters because each middleware wraps the ones after it:

| # | Middleware | Must come before | Why |
|---|---|---|---|
| 1 | `UseForwardedHeaders` | everything | The rate limiter and logs must see the **real** client IP |
| 2 | `UseCors` | auth | A CORS **preflight** (`OPTIONS`) has no token. It has to be answered before authentication rejects it |
| 3 | `UseAuthentication` | authorization | Authorization needs `HttpContext.User` populated |
| 4 | `UseAuthorization` | endpoints | Enforces the fallback policy and `[Authorize(Roles = Admin)]` |
| 5 | `UseRateLimiter` | endpoints | Applies the per-endpoint policies |

- The OpenAPI and Scalar endpoints call `.AllowAnonymous()`. Otherwise the fallback policy
  would make the docs return 401.
- In **production**, unhandled exceptions return a generic 500. In **Development**, the
  developer exception page shows the stack trace.

:::caution[Gap]
The production exception handler writes `application/problem+json`
(`{ title, status }`), **not** the `ApiResponse` envelope, and it's registered after the
auth middleware, so it only wraps the endpoints. The Angular client copes (it falls back to
`error.message`), but for consistency the handler should write
`ApiResponse<object>.Fail(500, ...)` and be registered first in the pipeline.
:::
