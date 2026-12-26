---
name: db-sql-patterns
description: High-risk footgun guardrails and DB-first SQL patterns for idempotent schemas, SQLite (WAL mode, BEGIN IMMEDIATE), and SQL Server (T-SQL, XACT_ABORT, covering indexes).
---

# DB-First SQL Patterns (Footgun Guardrails)

Use this checklist when creating or modifying `.sql` schemas, migrations, indexes, or stored procedures (especially via `fullstack-engineer` when the `db` Stack Pack is not installed).

## 1. Strict DB-First & Zero Direct DB CLI Execution
- **FORBIDDEN — Code-First Migrations:** Never create or run EF Core Migrations (`dotnet ef migrations`, `*Migration.cs`) unless the repo explicitly opts out via `.antigravity-sdlc.json` (`allowEfMigrations: true` or `"preset": "code-first"` / `"third-party-relaxed"`) or `AGENTS.md`.
- **FORBIDDEN — Direct DB CLIs:** Never execute `sqlite3`, `sqlcmd`, `Invoke-Sqlcmd`, `psql`, `mysql`, `sqlpackage`, or `dotnet ef database update` via `run_command`.
- Verify `.sql` scripts via static inspection (`rg`/PowerShell) and provide concise DBA/user verification and rollback steps.

## 2. Idempotency & Safe Schema Evolution
- Make every script safely re-runnable (`IF NOT EXISTS`, `IF OBJECT_ID(...) IS NULL`, `CREATE OR ALTER PROCEDURE`, `CREATE INDEX IF NOT EXISTS`).
- Inspect existing tables/views/indexes/C# entities first to guarantee 100% table/column/type/nullability parity.
- Avoid destructive schema changes (`DROP COLUMN`, table renames) without a safe data migration path, and never use `SELECT *` in views/procedures.

## 3. SQLite Specifics
- Enable WAL & integrity pragmas at connection/bootstrap level (`PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;`).
- Use explicit transactions (`BEGIN IMMEDIATE ... COMMIT`) for batch inserts/updates to prevent `SQLITE_BUSY` write-upgrade races.
- Add targeted filter/composite indexes matching actual `WHERE`/`ORDER BY` predicates without over-indexing.

## 4. SQL Server (T-SQL) Specifics
- Always schema-qualify objects (`dbo.TableName`, `dbo.usp_ProcName`).
- Wrap multi-statement mutations in `SET NOCOUNT ON; SET XACT_ABORT ON; BEGIN TRY BEGIN TRAN ... COMMIT TRAN; END TRY BEGIN CATCH IF @@TRANCOUNT > 0 ROLLBACK TRAN; THROW; END CATCH;`.
- Avoid unnecessary cursors (prefer set-based SQL); use covering indexes (`INCLUDE (...)`) for hot read queries and explicit `WHERE` predicates + `@@ROWCOUNT` checks on mutations.
