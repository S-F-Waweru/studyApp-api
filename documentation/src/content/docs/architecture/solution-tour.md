---
title: "Solution tour: every folder"
description: "A map of the studyApp-api repository — what each project and folder contains, and which chapter explains it."
sidebar:
  order: 3
---

```text
studyApp-api/
├── studyApp.slnx                   # solution (new XML .slnx format)
├── Dockerfile                      # multi-stage build: sdk:10.0 → aspnet:10.0
├── docker-compose.yml              # db (pgvector:pg17) + api + optional ollama
├── scripts/claim-orphaned-rows.sql # adopt rows created before per-user ownership
├── documentation/                  # this site (Astro Starlight)
│
├── StudyApp.Domain/                # ── innermost layer: the vocabulary
│   ├── Entities/                   # Workspace, Folder, Note, Scribble, Document, VectorChunk,
│   │                               # ChatSession, ChatSessionScope, ChatMessage, NoteScribbleLink,
│   │                               # AiSettings, RefreshToken, IOwnedEntity
│   └── Enums/                      # ScopeType, ChatScopeType, ChatRole, IndexStatus, AiProviderType
│
├── StudyApp.Application/           # ── use cases + ports (interfaces)
│   ├── Ai/                         # provider interfaces, model config records, AiSettingsService, defaults
│   ├── Auth/                       # DTOs, IAuthService, ITokenService, ICurrentUser, Roles, AuthOptions
│   ├── Chat/                       # ChatService, SystemPromptBuilder, DTOs, ChatTurn, RetrievalResult
│   ├── Common/                     # ApiResponse<T>, ResourceNotFoundException, IEmailSender, IOwnershipFilterBypass
│   ├── Documents/ Notes/ Scribbles/ Folders/ Workspaces/   # CRUD services + DTOs
│   ├── Embeddings/                 # ExtractionPipeline (version, token estimate), ExtractedBlock, ITextExtractor
│   ├── Events/                     # DomainEvent, DomainEventType, SourceType, IEventPublisher
│   ├── Indexing/                   # IIndexReindexService
│   ├── Repositories/               # every repository interface (+ ScoredChunk)
│   ├── Retrieval/                  # RetrievalService, RetrievalOptions
│   ├── Scoping/                    # ScopeResolver, RetrievalFilter, ScopeTarget
│   └── Storage/                    # IFileStorage
│
├── StudyApp.Infrastructure/        # ── adapters to the outside world
│   ├── Ai/                         # Ollama + OpenAI-compatible chat/embedding/vision providers,
│   │                               # Configured*Service, AiConnectionTester
│   ├── Email/                      # SmtpEmailSender, LoggingEmailSender, EmailOptions
│   ├── Embeddings/                 # TextExtractor, DocumentChunker, ImageCaptioner, FileTypeDetector,
│   │   │                           # IndexReindexService, TextChunker (unused)
│   │   └── Readers/                # Pdf, OpenXml (docx/pptx), Spreadsheet, Markdown, ScribbleCanvas
│   ├── Events/                     # ChannelEventPublisher, EventProcessingWorker, LoggingEventPublisher
│   ├── Identity/                   # AppUser, AuthService, InviteService, TokenService, JwtOptions, IdentitySetup
│   ├── Migrations/                 # 15 EF Core migrations + model snapshot
│   ├── Persistence/                # AppDbContext (model + ownership filters), OwnershipFilterBypass
│   ├── Repositories/               # EF Core repository implementations
│   └── Storage/                    # LocalFileStorage
│
├── StudyApp.Api/                   # ── HTTP edge + composition root
│   ├── Program.cs                  # every DI registration and the middleware pipeline
│   ├── RateLimitPolicies.cs        # policy names "login" / "account"
│   ├── Controllers/                # ApiControllerBase + 9 controllers
│   ├── Filters/                    # ResourceNotFoundExceptionFilter → 404 envelope
│   ├── Identity/                   # HttpContextCurrentUser (ICurrentUser from the JWT "sub")
│   ├── appsettings*.json           # defaults: connection string, Ai, Jwt, Auth, Email, ForwardedHeaders
│   └── files/                      # (git-ignored) uploaded documents + extracted images
│
└── StudyApp.Tests/                 # ── xUnit
    ├── TestSupport.cs              # TestCurrentUser, TestDatabase, fakes
    ├── AuthServiceTests.cs         # register/login/lockout/refresh/reset/admin role
    ├── OwnershipFilterTests.cs     # global query filters + bypass
    ├── ScopeOwnershipTests.cs      # can't file into / link to another user's items
    └── RefreshTokenRotationPostgresTests.cs  # real-Postgres race test (skippable)
```

## Where each folder is explained

| Folder | Chapter |
|---|---|
| `Domain/Entities`, `Domain/Enums` | [Domain model](../domain-model/) |
| `Application/Ai`, `Infrastructure/Ai` | [3 · AI providers](../../ai-providers/overview/) |
| `Application/Events`, `Infrastructure/Events`, `Application/Embeddings`, `Infrastructure/Embeddings` | [4 · Indexing pipeline](../../indexing/overview/) |
| `Application/Scoping`, `Application/Retrieval`, `VectorChunkRepository` | [5 · Retrieval](../../retrieval/scope-resolver/) |
| `Application/Chat` | [6 · RAG chat](../../chat/chat-service/) |
| `Infrastructure/Persistence`, `Infrastructure/Repositories`, `Infrastructure/Migrations`, `Infrastructure/Storage` | [7 · Data & ownership](../../data/appdbcontext-and-ownership/) |
| `Application/Auth`, `Infrastructure/Identity`, `Infrastructure/Email`, `Api/Identity` | [8 · Auth & security](../../auth/overview/) |
| `Api/Controllers`, `Api/Filters`, `Application/Common`, CRUD services | [9 · API surface](../../api/envelope-and-errors/) |
| `StudyApp.Tests` | [Testing](../../operations/testing/) |

## A vertical slice to orient yourself

The smallest complete feature is **workspaces**. Follow one request through all layers:

```mermaid
sequenceDiagram
    participant C as WorkspacesController (Api)
    participant S as WorkspaceService (Application)
    participant R as IWorkrepository → WorkspaceRepository (Infrastructure)
    participant D as AppDbContext (Infrastructure)
    participant P as Postgres

    C->>S: CreateAsync(CreateWorspaceRequest)
    S->>S: new Workspace { Name, Description, CustomInstructions }
    S->>R: CreateAsync(workspace)
    R->>D: Workspaces.Add + SaveChangesAsync
    D->>D: StampOwnership() sets OwnerUserId from ICurrentUser
    D->>P: INSERT INTO "Workspaces" ...
    S-->>C: WorkSpaceDto
    C-->>C: Success(dto, 201) + Location header
```

Every other feature (notes, scribbles, documents, chat) follows the same
controller → service → repository → `AppDbContext` path, with extra steps (events,
retrieval, AI calls) in the service.
