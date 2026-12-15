# Fase 1 — Foundation VSA/CQRS, SQLite WAL (DB-First), Security Boundary & 6 Read-Only MCP Tools

- **Status:** **Selesai — Verified**
- **Prasyarat:** [Fase 0](file:///d:/Kevin/www/haspra/docs/phases/phase-0-prototype-and-contracts.md) selesai.
- **Referensi Kontrak Penuh:** [Haspra Specification.md](file:///d:/Kevin/www/haspra/docs/Haspra%20Specification.md) (Bagian 1–5).

---

## 1. Tujuan & Batasan Scope
Membangun pondasi penuh `.NET 10` (`Haspra.slnx`), custom CQRS Mediator + pipeline behaviors, persistence SQLite WAL DB-First (EF Core), abstraksi lintas-OS (Windows/Linux/macOS), dual-port Kestrel (`:5100` & `:5101`) beserta seluruh hardening keamanan & OAuth 2.1 Discovery/Dual-Auth Bearer, Gate 1–2, serta **6 MCP tools read-only**.

- **Masuk Scope Fase 1:** Solution scaffold, `AGENTS.md`, VSA/Mediator core, `Result<T>`/`HaspraError`, `HaspraDbContext` + `Sql/schema.sql`, OS abstractions, Dual-Port Kestrel + security middlewares (termasuk endpoint dasar `:5101` `GET /admin/api/health` dan `POST /admin/api/controls/pause` via `SetPausedCommand`), `BearerTokenAuthService` (Dual-Auth `haspra_at_*` & `haspra_live_*`, hot-reload `secrets.dat`, first-run bootstrap), OAuth 2.1 metadata discovery (`/.well-known/*`), `WorkspacePathGuard`, nested `.gitignore` compiler, Hard Secret Denylist, `OutputRedactor`, `SpillCacheStore`, 6 slice read-only MCP tools, dan xUnit suite Fase 1.
- **Ditunda ke Fase 2:** `apply_edits` (`AtomicEditEngine`), `run_checks` (`ControlledProcessRunner` + `SdlcGuardrailBridge`), `ApprovalGateService` (termasuk Opsi 1 `/oauth/authorize` consent queue & `/oauth/token`), `SessionRuleStore`, `LoopBreaker`, SSE `mode_changed` broadcast pada `SetPausedCommand`, serta sisa 17 endpoint Admin API.
- **Ditunda ke Fase 3:** Embedding `wwwroot/index.html` (`EmbeddedResource`), SSE live wiring penuh ke UI, uji E2E Gemini Web, dan publish single-file binary lintas-OS.

---

## 2. Deliverables & Checklist Komponen

### A. Repo & Solution (`Haspra.slnx`)
- [x] Buat `AGENTS.md` (`<= 4 KB`, mengunci stack `.NET 10`, VSA/CQRS, DB-First SQLite tanpa EF migrations, arah dependency 4 project, perintah build/test).
- [x] Scaffold `Haspra.slnx` dengan 4 project + 1 test project (`net10.0`, nullable enabled, implicit usings):
  - `src/Haspra.Core/Haspra.Core.csproj` *(leaf — nol reference ke `Security`/`Execution`)*
  - `src/Haspra.Security/Haspra.Security.csproj` *(reference `Haspra.Core` saja)*
  - `src/Haspra.Execution/Haspra.Execution.csproj` *(reference `Haspra.Core` saja)*
  - `src/Haspra.Host/Haspra.Host.csproj` *(composition root — reference `Core`, `Security`, `Execution`)*
  - `tests/Haspra.Tests/Haspra.Tests.csproj` *(xUnit)*

### B. `Haspra.Core` — Foundation, Mediator, DB-First SQLite & Read-Only Slices
- [x] **Common:**
  - `Result<T>` & `HaspraError(ErrorCode, Gate, Message, Retryable, ValidationErrors?)`.
  - `HaspraOptions` (`config.json` lengkap: ports, `PublicMcpUrl`, `AllowedHosts`, `AllowedOrigins`, `AllowedAdminHosts`, `SdlcBundlePath`, `ApprovalTimeoutSeconds`, `MaxPendingApprovals`, `OAuth`, `RunChecks`, `SpillCache`, `LoopBreaker`, `Workspaces`) + `IValidateOptions<HaspraOptions>` + `ValidateOnStart()`.
  - Kontrak interface: `IHaspraPathProvider`, `ISecretProtector`, `IBearerTokenAuthService`, `IWorkspacePathGuard`, `IGitIgnoreMatcher`, `IOutputRedactor`, `ICodeSearchEngine`, `IOutlineExtractor`, `IGitContextService`, `ISpillCacheStore`, `IHaspraEventBroadcaster`.
- [x] **Custom CQRS Mediator (`Mediator/`):**
  - `IMediator`, `IRequest<TResponse>`, `IRequestHandler<TRequest, TResponse>`, `IPipelineBehavior<TRequest, TResponse>`, marker `IMcpToolRequest`.
  - `LoggingBehavior` (`Microsoft.Extensions.Logging` terstruktur, bebas rahasia).
  - `ValidationBehavior` (`FluentValidation` → `Result<T>.Failure(VALIDATION_FAILED)`, tanpa exception).
  - `SecurityGateBehavior` (Fase 1: Gate 1 Pause Switch + Gate 2 Path/Secret Guard untuk `IMcpToolRequest`).
  - `AuditBehavior` (Gate 5: tulis ke SQLite `audit_entries` + redaksi via `IOutputRedactor`).
- [x] **Data (`Data/`):**
  - `Sql/schema.sql` (embedded/idempotent DDL kanonik: `workspaces`, `audit_entries`, `CHECK` constraints, 3 indexes, `PRAGMA user_version = 1`).
  - `HaspraDbContext` + `SqlitePragmaConnectionInterceptor` (`DbConnectionInterceptor.ConnectionOpenedAsync` → `PRAGMA busy_timeout=5000; synchronous=NORMAL; foreign_keys=ON;`) didaftarkan lewat **`AddDbContextFactory<HaspraDbContext>`**.
  - `DbFirstSchemaInitializer` (eksekusi `schema.sql`, set Unix `0700`/`0600`, seed `Workspaces` dari `config.json` jika tabel `workspaces` kosong).
- [x] **6 Vertical Slices Read-Only (`Features/McpTools/`):**
  - `ListWorkspaces` (Handler + Validator + DTO).
  - `BatchSearch` (`1..20` queries, `text`/`regex`/`glob`, `8.8 KB` budget + spill pointer).
  - `QuickOutline` (`1..30` relative paths, `8.8 KB` budget + spill pointer).
  - `ReadSlices` (`slices` XOR `spillId` dengan regex `^sp_[0-9]{8}_[a-z0-9]{6,16}$`, tolak file biner).
  - `GitStatusDiff` (`status`, `diff_unstaged`, `diff_staged`, `diff_stat`; wajib `--` sebelum `path`; `NOT_A_GIT_REPOSITORY` non-fatal).
  - `LoadSdlcContext` (`agent`/`rule`/`skill`, regex `name` `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`, dual-layout `SdlcBundlePath`, Silent Skip bila kosong).

### C. `Haspra.Security` — Path Guard, Secrets & Auth
- [x] `HaspraPathProvider` (Windows `%LOCALAPPDATA%\Haspra\`, Linux `~/.config/haspra/` + `~/.cache/haspra/`, macOS `~/Library/Application Support/Haspra/` + `~/Library/Caches/Haspra/`).
- [x] `ISecretProtector`: `WindowsDpapiSecretProtector` (`OperatingSystem.IsWindows()`) & `UnixFileModeSecretProtector` (`0600` + atomic temp-rename).
- [x] `BearerTokenAuthService`: Dual-Auth (`haspra_at_*` & `haspra_live_*`), `CryptographicOperations.FixedTimeEquals`, `LastWriteTimeUtc` + hash-miss hot-reload, fail-fast saat `secrets.dat` corrupt, first-run bootstrap (cetak plaintext OAuth `Client ID`/`Client secret` & Static PAT **sekali** ke stdout).
- [x] `WorkspacePathGuard`: normalisasi `Path.GetFullPath`, walk-up ancestor `ResolveLinkTarget(returnFinalTarget: true)` (termasuk macOS `/var`→`/private/var`, `/tmp`→`/private/tmp`), blokir `..`, UNC `\\`, `\\?\`, drive root mentah, Windows NTFS ADS `:`, reserved device names (`CON`..`LPT9`), trailing dot/space, segmen `.git` (file/dir), Protected System/Self-Data Dir Denylist, dan case-insensitive Hard Secret Denylist.
- [x] `NestedGitIgnoreMatcher` (`depth <= 8`, mendukung `!negation`, trailing `/`, leading `/`, `*`/`**`).
- [x] `OutputRedactor` (redaksi `haspra_live_*`, `haspra_at_*`, `haspra_rt_*`, `haspra_secret_*`, `Authorization: Bearer ...`, blok `PRIVATE KEY`).

### D. `Haspra.Execution` — Read-Only Engines & Spill Store
- [x] `SpillCacheStore`: budget `8.8 KB UTF-8` dengan pemotongan **UTF-8 rune/line boundary aman**, tulis `<cache>/spills/<spillId>.txt` (`0700`/`0600`), maks `2 MiB`/file, rotasi FIFO `20` file, purge on shutdown.
- [x] `CodeSearchEngine`: `rg --no-follow` jika tersedia di `PATH`, fallback managed .NET parallel scanner yang melompati `FileAttributes.ReparsePoint`, file biner (`NUL` di 8 KB awal), nested `.gitignore`, dan Hard Secret Denylist.
- [x] `OutlineExtractor`: managed regex + brace/indent block scanner ringan (C#, TS/JS, Svelte, HTML/Razor, SQL, Python, JSON/YAML — nol Roslyn/Tree-sitter native).
- [x] `GitContextService`: deteksi branch aktif, `isOnProtectedBranch`, serta read-only `git status`/`git diff` memakai `ArgumentList` langsung + separator `--`.

### E. `Haspra.Host` — Dual-Port Kestrel, Hardening & MCP Endpoint
- [x] Dual-port Kestrel (`127.0.0.1:5100` & `127.0.0.1:5101`) + single-instance port-conflict fail-fast diagnostic; **nol `UseHttpsRedirection()`**.
- [x] Port-isolation middleware (`LocalPort == 5100` memaksa `/admin/*` → `404`; `LocalPort == 5101` hanya rute admin).
- [x] Port `:5100` hardening: `ForwardedHeaders` (`KnownProxies = 127.0.0.1, ::1` + `CF-Connecting-IP`), `AllowedHosts`, `Origin` (boleh absen; bila hadir wajib masuk `AllowedOrigins`), `MaxRequestBodySize = 2 MiB`, `401` rate-limiter (`10` gagal/`60s`/IP → `429 Retry-After: 60`, maks `10.000` bucket IP), `GET /healthz` (`{"status":"ok"}`), RFC 9728 `/.well-known/oauth-protected-resource` (+ `/mcp`), RFC 8414 `/.well-known/oauth-authorization-server`, dan `app.MapMcp("/mcp").RequireAuthorization("HaspraMcpBearer")` (`ModelContextProtocol.AspNetCore 1.4.2`, `options.Stateless = true` untuk `POST /mcp`, RFC 9728 `401` + rate-limit `429` ditangani `HaspraMcpBearerAuthenticationHandler`, error via `CallToolResult.IsError = true`).
- [x] Port `:5101` hardening: strict `Host` allowlist (`403`), zero CORS, `Sec-Fetch-Site: cross-site` → `403`, `Origin` + `X-Haspra-Csrf` nonce + `Content-Type: application/json` untuk mutasi, security headers (`nosniff`, `no-store`, `no-referrer`, strict CSP).
- [x] CLI subcommands dasar: `haspra` (run), `haspra init`, `haspra check-config`.

---

## 3. Mandatory xUnit Test Matrix (`tests/Haspra.Tests`)
| Kategori | Kasus Uji Wajib |
| :--- | :--- |
| **VSA / Mediator & DB** | Urutan registrasi DI `Logging → Audit (post-execution unwind) → Validation → SecurityGate → Handler` (`IMediator.SendAsync(...)`, reject Gate 1–2 tetap teraudit); FluentValidation return `Result.Failure` tanpa throw; idempotent `DbFirstSchemaInitializer` (run 2x aman); `SqlitePragmaConnectionInterceptor` aktif pada koneksi `IDbContextFactory` paralel. |
| **Path & Secret Guard** | Path traversal `..`, symlink escape (existing & ancestor `create`), macOS `/var`→`/private/var`, UNC `\\server\share`, `\\?\`, drive root `C:\`/`/`, Windows NTFS ADS `file:ads`, reserved device names (`CON`, `NUL`, `COM1`), `.git` file & folder, case-insensitive secret denylist (`.ENV`, `Appsettings.Secrets.Json`), Protected System/Self-Data Dir denylist. |
| **Read-Only Tools & Spill** | 6 MCP tools happy path; `8.8 KB` UTF-8 multi-byte boundary truncation → `spillId` pagination via `read_slices`; `spillId` & `load_sdlc_context.name` traversal regex rejection; binary file `BINARY_FILE_UNSUPPORTED`; `git_status_diff` non-git repo (`NOT_A_GIT_REPOSITORY`) & flag injection `--`; `load_sdlc_context` dual-layout & Silent Skip; `OutputRedactor` scrubbing. |
| **Dual-Port & Auth** | Port `:5100` menolak `/admin/*` (`404`); `401` mengembalikan `WWW-Authenticate: Bearer resource_metadata=...`; rate-limit `401` ke-11 → `429`; Dual-Auth `haspra_at_*` & `haspra_live_*`; `Origin` absent diizinkan, `Origin` tak terdaftar ditolak; Port `:5101` menolak `Host` DNS-rebinding (`403`), `Sec-Fetch-Site: cross-site` (`403`), CSRF hilang (`403 CSRF_INVALID`), dan zero CORS. |

---

## 4. Definition of Done (Exit Gate Fase 1)
- [x] `dotnet build Haspra.slnx` & `dotnet test Haspra.slnx` **100% PASS** tanpa warning kritis.
- [x] Nol EF Core Code-First migrations; nol circular project references.
- [x] Seluruh 6 read-only MCP tools dapat dipanggil lewat Streamable HTTP `POST http://127.0.0.1:5100/mcp` dengan Bearer Token, tercatat di SQLite `haspra.db`, dan respons error terstruktur via `CallToolResult.IsError = true`.
- [x] Lanjut ke [Fase 2 — Write Engine, Guardrails, Approval Gate & OAuth 2.1 Consent](file:///d:/Kevin/www/haspra/docs/phases/phase-2-write-guardrails-approval-oauth.md).
