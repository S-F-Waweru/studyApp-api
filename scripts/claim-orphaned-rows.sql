-- Assigns every row created before per-user ownership (OwnerUserId IS NULL) to one user.
-- Those rows are invisible to everyone until this runs. Safe to re-run: it only touches NULLs,
-- and it aborts without changing anything if the email does not match exactly one user.
--
--   docker exec -i studyapp-db psql -U postgres -d studyapp -v email=you@example.com < scripts/claim-orphaned-rows.sql
--   psql "host=localhost port=5433 dbname=studyapp user=postgres" -v email=you@example.com -f scripts/claim-orphaned-rows.sql
--
-- Folders, chat messages, chat targets and note/scribble links have no owner column; they follow
-- their workspace / session / note automatically.

\set ON_ERROR_STOP on

BEGIN;

CREATE TEMP TABLE claim_owner ON COMMIT DROP AS
SELECT "Id" FROM "AspNetUsers" WHERE "NormalizedEmail" = upper(:'email');

DO $$
BEGIN
    IF (SELECT count(*) FROM claim_owner) <> 1 THEN
        RAISE EXCEPTION 'expected exactly one user with that email, found %', (SELECT count(*) FROM claim_owner);
    END IF;
END $$;

UPDATE "Workspaces"   SET "OwnerUserId" = (SELECT "Id" FROM claim_owner) WHERE "OwnerUserId" IS NULL;
UPDATE "Notes"        SET "OwnerUserId" = (SELECT "Id" FROM claim_owner) WHERE "OwnerUserId" IS NULL;
UPDATE "Scribbles"    SET "OwnerUserId" = (SELECT "Id" FROM claim_owner) WHERE "OwnerUserId" IS NULL;
UPDATE "Documents"    SET "OwnerUserId" = (SELECT "Id" FROM claim_owner) WHERE "OwnerUserId" IS NULL;
UPDATE "ChatSessions" SET "OwnerUserId" = (SELECT "Id" FROM claim_owner) WHERE "OwnerUserId" IS NULL;

COMMIT;
