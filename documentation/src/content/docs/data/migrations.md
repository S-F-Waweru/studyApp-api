---
title: "Migrations: the schema's history"
description: "The 15 EF Core migrations in order, what each added, how the ownership backfill works, and the rules for adding new ones safely."
sidebar:
  order: 4
---

Migrations live in `StudyApp.Infrastructure/Migrations/`. Each is a C# class with `Up` (apply)
and `Down` (revert), plus a generated `.Designer.cs`. `AppDbContextModelSnapshot.cs` is EF's
picture of the current model, which it diffs against when you add the next migration.

## The timeline

| # | Migration | What it does |
|---|---|---|
| 1 | `InitalWrkSpace` | `Workspaces` table |
| 2 | `AddFolder` | `Folders` with self-FK `ParentFolderId` (`Restrict`) |
| 3 | `AddNote` | `Notes` + index `(ScopeId, ScopeType)` |
| 4 | `AddDocumentAndVectorChunk` | **`CREATE EXTENSION vector`**, `Documents`, `Scribbles`, `NoteScribbleLinks`, `VectorChunks` with `vector(768)` |
| 5 | `AddChat` | `ChatSessions`, `ChatMessages` (`RetrievedChunkIds uuid[]`) |
| 6 | `InitialWorkspace` | Empty (no schema change) |
| 7 | `AddAiSettingsAndWorkspaceContext` | `Workspaces.Description`, `CustomInstructions`; `AiSettings` table |
| 8 | `AddGuardrailsAndWorkspaceContext` | Empty |
| 9 | `Phase0ChunkMetadata` | Chunk provenance (`SourceTitle`, `HeadingPath`, `Locator`, `Kind`, `ChunkIndex`, `TokenCount`, `ImagePath`, `ContentHash`, `PipelineVersion`) and indexing status columns on documents/scribbles |
| 10 | `Phase3ChatScopeTargets` | `ChatSessionScopes` (multi-target chats), `Workspaces.OwnerUserId`, `ChatSessions.CreatedByUserId` |
| 11 | `Phase4RetrievalAndVision` | `ChatMessages.SourcesJson`; `AiSettings.Vision*` |
| 12 | `Phase7Identity` | ASP.NET Identity tables (`AspNetUsers`, `AspNetRoles`, …) |
| 13 | `Phase7RefreshTokens` | `RefreshTokens` + unique `TokenHash`, `(UserId, FamilyId)` |
| 14 | `Phase7OwnershipExpand` | `OwnerUserId` on notes, scribbles, documents; owner-first indexes; FKs to `AspNetUsers`; **backfill** |
| 15 | `AddInvites` | `Invites` + unique `TokenHash`, index on `Email` |

The "Phase" names follow the build order: retrieval metadata (0) → multi-target chat (3) →
citations and vision (4) → identity and ownership (7).

## The ownership backfill (expand / contract)

Adding a required owner to tables that already have rows can't happen in one step. Migration 14
uses the **expand** half of *expand/contract*:

1. **Expand:** add `OwnerUserId` as **nullable** columns and indexes.
2. **Backfill** with SQL in the same migration:

```sql
-- workspaces first: the statements below read OwnerUserId from them
UPDATE "Workspaces" SET "OwnerUserId" = '<legacy-owner-id>'::uuid WHERE "OwnerUserId" IS NULL;

UPDATE "Notes" t SET "OwnerUserId" = CASE
    WHEN lower(t."ScopeType") = 'workspace' THEN
        (SELECT w."OwnerUserId" FROM "Workspaces" w WHERE w."Id" = t."ScopeId")
    WHEN lower(t."ScopeType") = 'folder' THEN
        (SELECT w."OwnerUserId" FROM "Folders" f JOIN "Workspaces" w ON w."Id" = f."WorkspaceId"
         WHERE f."Id" = t."ScopeId")
END
WHERE t."OwnerUserId" IS NULL;
-- same for Documents, Scribbles, ChatSessions
```

   Items inherit the owner of the workspace they're filed in (directly or through a folder).
   "No `ELSE` in the CASE": a row whose scope no longer exists stays `NULL` on purpose, so it's
   reported instead of silently adopted.
3. **Contract** (a later migration, not yet written): once every row has an owner, make the
   column `NOT NULL`.

`scripts/claim-orphaned-rows.sql` is the manual tool for adopting remaining `NULL`-owner rows
into a chosen account:

```bash
docker exec -i studyapp-db psql -U postgres -d studyapp -v email=you@example.com < scripts/claim-orphaned-rows.sql
```

## Commands

```bash
# create a migration after changing entities or OnModelCreating
dotnet ef migrations add <Name> --project StudyApp.Infrastructure --startup-project StudyApp.Api

# apply to the database in ConnectionStrings:Default
dotnet ef database update --project StudyApp.Infrastructure --startup-project StudyApp.Api

# see the SQL without running it
dotnet ef migrations script --idempotent --project StudyApp.Infrastructure --startup-project StudyApp.Api
```

`--project` is where the `DbContext` and migrations live, and `--startup-project` provides
configuration and DI. In Docker, `Db__MigrateOnStartup=true` runs `MigrateAsync()` at boot.

## Rules

1. **Never edit an applied migration.** Other databases have already run it. Add a new one.
2. **Required columns: expand → backfill → contract**, across separate deployments.
3. **Raw SQL for things EF can't model**: extensions (`CREATE EXTENSION vector`), HNSW/GIN
   indexes, generated `tsvector` columns, data backfills. Use `migrationBuilder.Sql(...)`.
4. **Changing the vector dimension** (e.g. to 1,536) is a schema change *and* a data change:
   alter the column type, then re-embed every chunk (old vectors can't be converted).
5. **Empty migrations** (6, 8) are harmless. They appear when `migrations add` runs with no model
   change.
