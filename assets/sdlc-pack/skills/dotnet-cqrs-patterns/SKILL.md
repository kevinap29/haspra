---
name: dotnet-cqrs-patterns
description: High-risk footgun guardrails and implementation patterns for .NET Core / .NET 6–11, ASP.NET Core, Vertical Slice, CQRS, LINQ/EF Core, and Dapper/SQLite.
---

# .NET 6–11 & CQRS Patterns (Footgun Guardrails)

Use this checklist when implementing or modifying .NET Core / .NET 6–11 backend code (especially via `fullstack-engineer` when the `dotnet` Stack Pack is not installed).

## 1. Architecture & Reuse
- Mirror the repo's existing style (Vertical Slice/CQRS Command, Query, Handler, Validator, Response/DTO, or Controller/Service/Minimal API) without forced rewrites or unrequested NuGet packages.
- Reuse existing custom mediator abstractions, `DbContext`, and `ISqliteConnectionFactory` / Dapper helpers.
- Follow existing constant conventions (`Constants.cs`, `Messages.resx`, static classes); create `[Name]Constant.cs` only if none exists.

## 2. LINQ / EF Core First & DB-First Guardrail
- When EF Core / LINQ is already used in the module, **MUST** use LINQ & `DbContext` (`.AsNoTracking()` for read-only queries, explicit pagination/bounds—never unbounded `.ToList()`).
- **FORBIDDEN:** Raw SQL template strings / string interpolation in EF modules. Use parameterized SQL (`ISqliteConnectionFactory` / Dapper / ADO.NET) only in non-EF modules.
- **FORBIDDEN:** Creating or running EF Core Code-First Migrations (`dotnet ef migrations`, `*Migration.cs`, `dotnet ef database update`) unless the repo explicitly opts out via `.antigravity-sdlc.json` (`allowEfMigrations: true` or `"preset": "code-first"` / `"third-party-relaxed"`) or `AGENTS.md`.

## 3. Async, Safety & Mutation Atomicity
- Propagate `CancellationToken` through every async controller/handler/EF/HTTP call; never block with `.Result` or `.Wait()`.
- **Validate-Before-Allocate:** Validate inputs and auth/ownership guards before opening connections or allocating resources.
- **Atomic Mutations:** Wrap multi-step writes in a single-owner transaction (`using`), enforce `WHERE` predicates + affected-row checks, and return structured `Result` / `ProblemDetails` without swallowing exceptions.

## 4. SOLID & Anti-Wrong Abstraction (Rule of Three)
- Search existing helpers/validators/queries (`rg -n ... .`) before adding new ones.
- Never merge distinct business flows with boolean-flag soup; keep separate until `>= 3` stable cases, and split stale abstractions via **Inline & Split**.
- Isolate pure domain logic from I/O (DB/HTTP/clock via thin interfaces or `Func<>`) for unit testability (**SRP/DIP**); keep interfaces lean (**ISP**); forbid `NotImplementedException` (**LSP**).

## 5. Windows AV/EDR False-Positive Hygiene (CLI / Daemon / Desktop)
- **Forbidden Behavioral Patterns (`[CRITICAL]` in QA — unless explicitly requested by user or documented opt-in in repo `AGENTS.md`):**
  - Hidden LOLBin launchers & stealth persistence: `conhost.exe --headless`, `mshta`/`wscript` hidden launchers, or `schtasks` XML with `<Hidden>true</Hidden>` launching unsigned binaries from user-writable paths (e.g., `%LOCALAPPDATA%`).
  - Invasive cross-process inspection/termination: P/Invoke `ntdll.dll!NtQueryInformationProcess`, `OpenProcess`, or cross-process `Kill` for managing your own daemon/worker lifecycle.
  - Download-and-execute cradles (piping remote HTTP fetch output directly into a shell/script interpreter) in runtime code, scripts, or CI.
- **Required Native-Safe Alternatives:**
  - **Background/tray daemon on Windows:** Use a thin `<OutputType>WinExe</OutputType>` launcher or Windows Service (`UseWindowsService()`).
  - **Daemon stop/restart & child lifecycle:** Use cooperative shutdown via Named `EventWaitHandle`, a loopback graceful shutdown endpoint, or a PID lockfile + owned child process tracking.
- **Packaging & Signing Hygiene (`[WARNING]` in QA):**
  - Populate PE VersionInfo metadata in `.csproj` (`Product`, `Company`, `Description`, `Copyright`).
  - Avoid combining `PublishSingleFile=true` + `EnableCompressionInSingleFile=true` + `IncludeNativeLibrariesForSelfExtract=true` on unsigned Windows `.exe` builds (prefer multi-file zip or non-self-extracting layout when unsigned).
  - For distributed Windows binaries, recommend optional Authenticode signing (e.g., Azure Trusted Signing) or documented AV exclusion guidance for internal/non-OSS projects.

## 6. Verification
- Run `dotnet build` and targeted `dotnet test` before reporting completion, and include exact final DTO property names, types, and nullability.
