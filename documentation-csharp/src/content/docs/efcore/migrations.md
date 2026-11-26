---
title: "Migrations"
description: "Creating and evolving the database schema with dotnet ef migrations, what a migration file contains, applying migrations, and the rules for changing a schema safely."
sidebar:
  order: 3
---

## Code first

With EF Core you change **C# classes**, and **migrations** turn the change into SQL that updates the
database schema.

```bash
dotnet ef migrations add InitialCreate        # compare model vs. last snapshot → generate a migration
dotnet ef database update                     # apply pending migrations to the database
```

This creates:

```text
Migrations/
├── 20261126090000_InitialCreate.cs           # Up() and Down()
├── 20261126090000_InitialCreate.Designer.cs  # metadata
└── AppDbContextModelSnapshot.cs              # EF's picture of the current model
```

```csharp
public partial class InitialCreate : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Workspaces",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_Workspaces", x => x.Id));
        // ...
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "Workspaces");
    }
}
```

## Evolving the schema

1. Add a property: `public string? Description { get; set; }`.
2. `dotnet ef migrations add AddWorkspaceDescription`. The generated `Up` contains an `AddColumn`.
3. `dotnet ef database update`.

Useful commands:

```bash
dotnet ef migrations list
dotnet ef migrations remove                   # delete the LAST migration (only if not applied anywhere)
dotnet ef migrations script --idempotent      # SQL script for production deployment
dotnet ef database update PreviousMigration   # roll back to an earlier migration
```

**Multi-project solutions** (like StudyApp) say where the context lives and which project provides
the configuration:

```bash
dotnet ef migrations add AddX --project StudyApp.Infrastructure --startup-project StudyApp.Api
```

## Custom SQL in a migration

Some things EF can't express (database extensions, special indexes, data fixes):

```csharp
migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS vector;");
```

That's how StudyApp enables pgvector for AI embeddings.

## Rules

1. **Never edit a migration that's already applied** somewhere. Add a new one.
2. **Commit migrations** with the code that needs them.
3. **Adding a required column to a table with data:** add it nullable → fill it → make it required,
   in separate steps (*expand / contract*).
4. Review the generated `Up()` before applying. Renames sometimes show up as drop + add, which loses
   data.

:::tip[Where StudyApp uses this]
[Migrations: the schema's history](/doc/studyapp/latest/data/migrations/) walks through StudyApp's
14 migrations, including an expand/backfill migration for per-user ownership.
:::

## Exercises

1. Create the initial migration for the `Workspace`/`Note` model from the previous lessons and apply it.
   Open `psql` (`docker exec -it learn-pg psql -U postgres -d notes`) and run `\d "Notes"`.
2. Add `Description` to `Workspace`, create and apply a migration, and look at the generated `Up`.
3. Run `dotnet ef migrations script` and read the SQL.

<details>
<summary>Solutions</summary>

```bash
dotnet ef migrations add InitialCreate
dotnet ef database update
docker exec -it learn-pg psql -U postgres -d notes -c '\d "Notes"'

# after adding Description
dotnet ef migrations add AddWorkspaceDescription
dotnet ef database update
# Up() contains:
#   migrationBuilder.AddColumn<string>(name: "Description", table: "Workspaces",
#       type: "character varying(2000)", maxLength: 2000, nullable: true);
```

</details>
