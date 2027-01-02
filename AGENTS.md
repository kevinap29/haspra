# Haspra — Engineering & Agent Rules

## Stack & Packaging
- **Runtime & MCP:** `.NET 10` (`net10.0`), `Nullable=enable`, `ImplicitUsings=enable`, `ModelContextProtocol.AspNetCore 1.4.2` (dual Streamable HTTP `/mcp` + local `--stdio`; 8 tools registered via `AddHaspraMcpTools()` / `HaspraMcpSchemaOptions` with JSON Schema 2020-12 constraints, typed `outputSchema`, and dual `TextContentBlock` + `StructuredContent`).
- **Vaultra Memory (`repo_name`):** `haspra`
- **Built-In SDLC Pack & CLI:** Embedded 11 agents / 4 rules / 5 skills (`assets/sdlc-pack/`), native C# guardrails (`BuiltInSdlcGuardrailEvaluator`, `haspra guardrail-check`), native C# `verify_gate`, `haspra doctor [--json]`, 7-target opt-in `haspra clients sync`, and OCI `server.json` (`io.github.kevinap29/haspra`, `deploy/glama.Dockerfile`).
- **Admin UI (`:5101`):** `admin-ui/` (Vite 6 + Svelte 5 Runes/`mount()` + Tailwind CSS v4 + TypeScript) compiled into 3 `.gitignore`d embedded assets in `src/Haspra.Host/wwwroot/` (`index.html`, `css/app.css`, `js/app.js`; 2-asset `EmbeddedAdminAssetCatalog`). `Haspra.Host.csproj` fails fast with `HASPRA001` (`VerifyEmbeddedAdminUi`) if `wwwroot/` is missing.
- **Packaging:** Platform-split non-AOT self-contained: `win-x64` unpacked multi-file bundle (`haspra-win-x64-bundle.zip` with `haspra.exe` CLI + `haspraw.exe` WinExe daemon, `PublishSingleFile=false`, `EnableCompressionInSingleFile=false`, `IncludeNativeLibrariesForSelfExtract=false`, `IsTransformWebConfigDisabled=true`, PE metadata in `Directory.Build.props`); `linux-x64`, `osx-arm64`, `osx-x64` remain compressed single-file (`PublishSingleFile=true`, `IncludeNativeLibrariesForSelfExtract=true`).
- **Architecture:** Vertical Slice Architecture (VSA) + Custom CQRS Mediator (`IMediator`, `IRequest<T>`, `IPipelineBehavior<TReq, TRes>`), Typed `Result<T>` / `HaspraError` (no exception-as-control-flow), FluentValidation, `Microsoft.Extensions.Logging`.
- **Persistence:** SQLite WAL mode + EF Core / LINQ (**DB-First ONLY** via idempotent `src/Haspra.Core/Data/Sql/schema.sql` and `DbFirstSchemaInitializer`).
  - **FORBIDDEN:** Never use `dotnet ef migrations` or EF Code-First migrations.
  - Always register `AddDbContextFactory<HaspraDbContext>` with `SqlitePragmaConnectionInterceptor` (`busy_timeout=5000; synchronous=NORMAL; foreign_keys=ON`).

## Project Dependency Direction (Zero Circular References)
- `src/Haspra.Core` — **Leaf project.** Zero references to `Haspra.Security` or `Haspra.Execution`. Defines contracts, `Result<T>`, Mediator, EF Core `HaspraDbContext`, and VSA `Features/*`.
- `src/Haspra.Security` — References `Haspra.Core` only.
- `src/Haspra.Execution` — References `Haspra.Core` only.
- `src/Haspra.Host` — Composition root; references `Core`, `Security`, `Execution`.
- `src/Haspra.WinHost` — Thin native `WinExe` (`haspraw`) background host (`net10.0`); references `Haspra.Host` only.
- `tests/Haspra.Tests` — xUnit suite; references all core/host projects.

## Security Invariants
- Dual-port Kestrel isolation: `:5100` (MCP + OAuth 2.1 + `/healthz`, never `/admin/*`) and `:5101` (localhost-only Admin UI/API, strict Host allowlist, zero CORS, CSRF nonce, `Sec-Fetch-Site` check). Never add `UseHttpsRedirection()`.
- All MCP tool errors MUST return structured `CallToolResult { IsError = true }` JSON (`errorCode`, `gate`, `message`, `retryable`), never raw unhandled exceptions.
- Never log raw tokens/secrets (`haspra_live_*`, `haspra_at_*`, `haspra_rt_*`, `haspra_secret_*`, or companion Vaultra `vlt_*`). Always scrub via `IOutputRedactor`.
- Gate 2 (`WorkspacePathGuard`, `.git` lock, Hard Secret Denylist) is absolute and cannot be bypassed.
- Windows AV-hygiene: NEVER add `ntdll.dll` / `OpenProcess` / cross-process `Process.Kill` or `conhost.exe --headless` / `<Hidden>true</Hidden>` in service/update/installer paths; always use native `WinExe` (`haspraw.exe`) and managed `EventWaitHandle` cooperative shutdown (`WindowsShutdownSignalHostedService`).

## Build & Test Commands
```bash
# 1. Build embedded Admin UI first (required on fresh clone; otherwise MSBuild HASPRA001)
cd admin-ui && npm ci && npm run check && npm run build && cd ..

# 2. Build & test .NET solution
dotnet build Haspra.slnx
dotnet test Haspra.slnx
```
