# Haspra — Architecture Specification (.NET 10 Cross-OS Local Workspace MCP)

- **Nama Proyek / Binary:** **Haspra** (`haspra.exe` CLI + `haspraw.exe` WinExe daemon di Windows, `haspra` di Linux/macOS) — dari *hasp* (pengait gembok mekanis) + *-ra*, gerendel lokal terkontrol antara Cloud AI dan disk proyek.
- **Target Runtime & Packaging:** `.NET 10` (`net10.0`) — Platform-split self-contained non-AOT: `win-x64` unpacked multi-file bundle (`haspra-win-x64-bundle.zip` dengan `PublishSingleFile=false` & PE metadata di `Directory.Build.props`); `linux-x64`, `osx-arm64`, dan `osx-x64` single-file binary (`PublishSingleFile=true`, `IncludeNativeLibrariesForSelfExtract=true`).
- **Arsitektur Backend:** **Vertical Slice Architecture (VSA)** + **Custom CQRS Mediator** (pipeline behaviors), **Typed `Result<T>` / `HaspraError`**, **FluentValidation**, **`Microsoft.Extensions.Logging`** bawaan, dan **Hybrid SQLite (WAL mode) + EF Core / LINQ (DB-First idempotent SQL, tanpa EF Code-First migrations)**.
- **Transport:** MCP Streamable HTTP (`POST /mcp`, `GET /mcp` SSE, `DELETE /mcp` — kompatibel dengan Remote MCP Connector Gemini Web).
- **Prinsip Isolasi:** 1 codebase lintas OS, di-install native per mesin (Windows, Linux, macOS) tanpa jembatan eksekusi lintas host.
- **Integrasi SDLC Bawaan & Opsional:** **Built-In Embedded SDLC Pack** aktif secara default pada instalasi baru (`UseBuiltInSdlcPack: true`, tanpa Node.js — 11 agents, 4 rules, 5 skills, `BuiltInSdlcGuardrailEvaluator`, dan `NativeVerifyGateRunner`). Mendukung prioritas **Custom `SdlcBundlePath`** (mis. `sdlc-guardrails.mjs` / `verify-gate.mjs` / `~/.gemini`) `>` **Built-In Pack** `>` **`SilentSkip`**.

---

## 1. Topologi & Isolasi Dual-Port (Kestrel)

Satu proses **Haspra** membuka dua listener Kestrel yang diisolasi ketat berdasarkan `HttpContext.Connection.LocalPort` melalui middleware port-guard sebelum routing.

| Listener | Bind Address | Eksposur Jaringan | Aturan Keamanan & Routing |
| :--- | :--- | :--- | :--- |
| **MCP Endpoint** | `127.0.0.1:5100` | Publik via Cloudflare Tunnel atau Caddy/Nginx (`https://haspra-<host>.domain/mcp`) | Hanya mengizinkan `/mcp` (`POST`/`GET`/`DELETE`), `/healthz` (`GET`), discovery OAuth (`/.well-known/oauth-protected-resource`, `/.well-known/oauth-protected-resource/mcp`, `/.well-known/oauth-authorization-server`), dan endpoint OAuth 2.1 (`/oauth/authorize`, `/oauth/authorize/{reqId}/status`, `/oauth/token`, `/oauth/revoke`). Wajib Dual-Auth Bearer (**OAuth 2.1 `haspra_at_*`** untuk Gemini Web **atau** **Static PAT `haspra_live_*`** untuk CLI/Cursor/curl; `FixedTimeEquals`; respons `401` menyertakan RFC 9728 `WWW-Authenticate: Bearer resource_metadata="https://<PublicHost>/.well-known/oauth-protected-resource"`), validasi `AllowedHosts`, aturan `Origin` sesuai MCP Streamable HTTP (**header `Origin` boleh absen** untuk panggilan server-to-server; **bila `Origin` hadir**, wajib cocok dengan `AllowedOrigins` di `config.json`, default `[]`), `MaxRequestBodySize = 2 MiB`, rate-limit kegagalan `401` per real client IP (**`10` gagal / `60s` / IP → `429 Too Many Requests` + `Retry-After: 60`**, bucket maks **`10.000`** IP; `ForwardedHeaders` `KnownProxies = 127.0.0.1, ::1` + `CF-Connecting-IP`), dan `/healthz` hanya mengembalikan `{"status":"ok"}`. **Dilarang menambahkan `UseHttpsRedirection()`**. Semua rute `/admin/*` dipaksa `404`. |
| **Admin UI & API** | `127.0.0.1:5101` | **Localhost-only** (VPS diakses lewat Tailscale atau `ssh -L 5101:127.0.0.1:5101 user@vps`) | Tidak pernah diteruskan ke tunnel/reverse proxy publik. Menyajikan Embedded Haspra Admin Dashboard (`wwwroot/index.html`, `wwwroot/css/app.css`, dan `wwwroot/js/app.js` hasil kompilasi `admin-ui/` sebagai **`EmbeddedResource`** agar portabel di single-file Linux/macOS maupun unpacked bundle Windows tanpa folder `wwwroot/` lepas via `GET /` & explicit allowlist `GET /admin/assets/{**assetPath}`), REST kontrol `/admin/api/*`, dan SSE Live Audit Trail. **Hardening anti-DNS-rebinding & anti-CSRF wajib aktif** (detail di bawah). |

### Integrasi `ModelContextProtocol.AspNetCore`, Built-In OAuth 2.1 + PKCE & `EmbeddedResource` UI
1. **MCP Streamable HTTP (`:5100`):**
   - Konfigurasi SDK (`ModelContextProtocol.AspNetCore 1.4.2`): `AddAuthentication(HaspraMcpBearerAuthenticationOptions.SchemeName).AddScheme<...>(...)` + `AddMcpServer(...).WithHttpTransport(o => o.Stateless = true).AddAuthorizationFilters().WithTools<HaspraMcpTools>()`, dipetakan eksplisit ke **`app.MapMcp("/mcp").RequireAuthorization("HaspraMcpBearer")`** (bukan root `/`).
   - **Mode `Stateless`:** Dipilih agar `POST /mcp` tahan terhadap reconnect Gemini Web dan restart daemon di balik Cloudflare Tunnel tanpa bergantung pada `Mcp-Session-Id` in-memory.
   - **Dual-Auth Opaque Bearer (`HaspraMcpBearer`):** Custom `AuthenticationHandler` memverifikasi token secara *constant-time* (`FixedTimeEquals`) terhadap SHA-256 hash di `secrets.dat` untuk dua tipe token: (a) **OAuth 2.1 Access Token (`haspra_at_*`)** dari Gemini Web / MCP client OAuth, dan (b) **Static Personal Access Token (`haspra_live_*`)** untuk CLI/Cursor/Antigravity/`curl`. Respons `401` (menyertakan header RFC 9728 `WWW-Authenticate: Bearer resource_metadata="..."`) dan rate-limit `429` ditangani langsung oleh `HaspraMcpBearerAuthenticationHandler.HandleChallengeAsync` bersama endpoint eksplisit `/.well-known/oauth-protected-resource` (+ `/mcp`) dan `/.well-known/oauth-authorization-server`.
   - **Keepalive Gate 4 (`notifications/progress` + SSE Comment Fallback):** Di MCP C# SDK, `IProgress<ProgressNotificationValue>` hanya mengirim `notifications/progress` jika client mengirim `progressToken` (jika tidak, SDK mengikat `NullProgress`). Oleh karena itu, selama menunggu Gate 4 (`75s`), Haspra: (a) melaporkan progress via `IProgress<ProgressNotificationValue>` setiap `10s` bila tersedia, **dan** (b) mengaktifkan SSE keepalive / dokumentasi `proxy-read-timeout >= 120s` pada tunnel/reverse proxy agar koneksi HTTP tidak diputus di detik ke-60.
2. **Built-In OAuth 2.1 + PKCE Server (`:5100` — Kompatibel Penuh Modal *Connect to an MCP server* Gemini Web, Nol External IdP):**
   - **Discovery (RFC 9728 & RFC 8414):**
     - `GET /.well-known/oauth-protected-resource` & `/.well-known/oauth-protected-resource/mcp`: mengembalikan `resource` (`PublicMcpUrl`), `authorization_servers: [PublicOrigin]`, `bearer_methods_supported: ["header"]`, `scopes_supported: ["mcp:tools"]`.
     - `GET /.well-known/oauth-authorization-server`: mengembalikan `issuer`, `authorization_endpoint`, `token_endpoint`, `revocation_endpoint`, `response_types_supported: ["code"]`, `grant_types_supported: ["authorization_code", "refresh_token"]`, `token_endpoint_auth_methods_supported: ["client_secret_post", "client_secret_basic"]`, `code_challenge_methods_supported: ["S256"]`, `scopes_supported: ["mcp:tools"]`. **Dynamic Client Registration (`/oauth/register`) sengaja dinonaktifkan** — hanya pre-registered `Client ID` + `Client secret` milik Haspra yang diterima.
   - **Local Dashboard Approval Consent Flow (Opsi 1 — Nol Password Internet, Nol Kode Pairing, Nol Countdown 5 Menit):**
     - Saat user memasukkan `MCP Server URL`, `Client ID`, & `Client secret` di Gemini Web lalu klik **Next**, browser membuka `GET /oauth/authorize`.
     - Haspra memvalidasi ketat: `response_type=code`, `client_id` (`FixedTimeEquals`), `code_challenge_method=S256` (PKCE wajib), `redirect_uri` terhadap allowlist `OAuth.AllowedRedirectUriPatterns` (default: `https://*.google.com/*`, `https://*.googleusercontent.com/*`, plus `http://127.0.0.1:*/*` & `http://localhost:*/*` untuk MCP Inspector — anti open-redirect), rate-limit `5` req/`60s`/IP, dan batas terpisah `MaxPendingOAuthApprovals = 3`.
     - Haspra menyajikan halaman tunggu mandiri (*"Waiting for local approval on 127.0.0.1:5101..."*) yang melakukan polling ke `GET /oauth/authorize/{reqId}/status` (terikat cookie `HttpOnly; SameSite=Lax; Secure` khusus sesi request, timeout **120 detik** *fail-closed*).
     - Secara bersamaan, kartu approval **`oauth_authorize`** muncul di **Pending Approvals** Dashboard lokal `127.0.0.1:5101` (menampilkan `Client ID`, `Redirect Host`, `Scope`, `PKCE: S256`, `Source IP`). **Kartu `oauth_authorize` TIDAK PERNAH bisa di-auto-approve bahkan saat `Auto-Approve (Full)` aktif** — selalu wajib klik manual `Approve Connection` atau `Reject` di `:5101`.
     - Begitu owner klik **`Approve Connection`**, Haspra menerbitkan **`authorization_code` sekali pakai (TTL 60 detik)** yang terikat pada `(client_id, redirect_uri, code_challenge, scope)` dan halaman tunggu langsung me-redirect browser kembali ke `redirect_uri?code=...&state=...`.
   - **Token Exchange & Rotating Refresh (`POST /oauth/token` & `POST /oauth/revoke`):**
     - `grant_type=authorization_code`: memverifikasi `client_id` + `client_secret` (`client_secret_post` atau HTTP Basic `client_secret_basic`, `FixedTimeEquals`), `code` 60s single-use, exact `redirect_uri`, dan PKCE `S256` (`SHA256(code_verifier) == code_challenge`). Mengembalikan **`access_token`** (`haspra_at_<43-char>`, TTL **24 jam / `86400s`**) dan **`refresh_token`** (`haspra_rt_<43-char>`, TTL **30 hari**, *rotating refresh token*).
     - `grant_type=refresh_token`: memverifikasi `client_id` + `client_secret` + hash `refresh_token`, menerbitkan pasangan `access_token` (24 jam) + `refresh_token` (30 hari) baru secara atomik dan menghanguskan refresh token lama (dengan deteksi replay: replay refresh token lama langsung me-revoke sesi tersebut).
     - `POST /oauth/revoke` (RFC 7009): menghanguskan access/refresh token atas permintaan client.
3. **Embedded Admin UI (`:5101`) *(Zero Loose `wwwroot/`)*:**
   - Source Admin UI dikelola di `admin-ui/` (**Vite 6 + Svelte 5 Runes (`mount()`) + Tailwind CSS v4 + TypeScript**) dan dikompilasi deterministik menjadi 3 file `.gitignore`d di `src/Haspra.Host/wwwroot/` (`index.html`, `css/app.css`, `js/app.js`) tanpa atribut `crossorigin`. Ketiga file dibundel sebagai `<EmbeddedResource>` eksplisit di `Haspra.Host.csproj` dengan `<Content Remove="wwwroot\**" />` serta target fail-fast `VerifyEmbeddedAdminUi` (`HASPRA001`) bila `wwwroot/` belum dibuild pada fresh clone.
   - Aset CSS/JS dilayani khusus pada `:5101` melalui `GET /admin/assets/{**assetPath}` berbasis *explicit allowlist* in-memory 2 aset (`AdminApiEndpoints.EmbeddedAdminAssetCatalog`: `css/app.css` & `js/app.js`, MIME `text/css; charset=utf-8` & `text/javascript; charset=utf-8`, nol disk I/O).
   - Saat melayani `GET /` pada port `:5101`, endpoint membaca manifest resource dan mengganti 3 placeholder deterministik di memori sebelum mengirim respons:
     - `<meta name="haspra-mode" content="mock" />` → `content="live"`
     - `<meta name="haspra-csrf" content="proto-csrf-nonce-20261215" />` → `content="<per-boot-256bit-nonce>"`
     - `<script type="module" src="/admin/assets/js/app.js"></script>` → `<script type="module" src="/admin/assets/js/app.js" nonce="<per-boot-csp-nonce>"></script>`

### Hardening Khusus Port Admin (`127.0.0.1:5101`)
Meskipun hanya bind ke loopback, browser lokal bisa membuka tab web eksternal yang mencoba serangan *DNS Rebinding* atau *Cross-Site Request Forgery (CSRF)* ke `http://127.0.0.1:5101/admin/api/*`. Port `:5101` wajib menegakkan:
1. **Strict `Host` Header Allowlist & Zero CORS:** Hanya menerima `127.0.0.1:5101`, `localhost:5101`, `[::1]:5101` (tolak `403 Forbidden` jika `Host` lain). **Dilarang mengirim header CORS (`Access-Control-Allow-Origin`) pada `:5101`.**
2. **Cross-Origin Read & Mutation Guard (`Sec-Fetch-Site`, `Origin`, `X-Haspra-Csrf`):**
   - Tolak `403 Forbidden` jika `Sec-Fetch-Site: cross-site` pada **seluruh** `/admin/api/*` (termasuk `GET /state`, `GET /stream`, `GET /audit`, `GET /audit/export`) **dan** `/admin/assets/*`, sambil tetap mengizinkan `same-origin` / `none` / absen serta navigasi langsung ke `GET /`.
   - Semua mutasi (`POST`, `PUT`, `DELETE` pada `/admin/api/*`) wajib memiliki `Origin` loopback yang cocok (atau tidak ada `Origin` untuk alat lokal), `Content-Type: application/json` (kecuali body kosong), dan header `X-Haspra-Csrf: <per-boot-nonce>` yang disuntikkan ke `<meta name="haspra-csrf">` saat menyajikan `index.html`. Jika nonce usang setelah daemon restart → `403` dengan `errorCode: "CSRF_INVALID"` (*"Haspra restarted — refresh halaman untuk memperbarui sesi admin"*).
3. **Security Headers & Strict CSP:** Kirim `X-Content-Type-Options: nosniff`, `Cache-Control: no-store`, `Referrer-Policy: no-referrer`, `Cross-Origin-Resource-Policy: same-origin`, dan CSP `default-src 'self'; script-src 'self' 'nonce-<boot>'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'`. UI produksi **tidak boleh** memuat CDN eksternal (`cdn.tailwindcss.com`, Google Fonts, dll.).

---

## 2. Struktur Solution (`Haspra.slnx`) & Arsitektur VSA + CQRS

Haspra mempertahankan batas tanggung jawab **5 project** (`Host`, `WinHost`, `Core`, `Security`, `Execution`) + `Haspra.Tests`, dengan **Vertical Slice Architecture (VSA)** & **Custom CQRS Mediator** sebagai tulang punggung orkestrasi fitur.

```text
haspra/
├── Haspra.slnx
├── Directory.Build.props
├── LICENSE                               # Apache License 2.0
├── README.md / README.id.md              # Dokumentasi ringkas bilingual (EN & ID)
├── AGENTS.md
├── .github/
│   ├── FUNDING.yml                       # Ko-fi & Trakteer sponsorship links
│   └── workflows/
│       ├── ci.yml                        # Build Admin UI artifact, matrix .NET test (ubuntu/windows), & website check
│       ├── release.yml                   # Build Admin UI artifact, matrix test, & cross-OS binary release
│       └── pages.yml                     # Deploy website/ (SvelteKit static) ke GitHub Pages
├── admin-ui/                             # Source Embedded Admin UI (:5101) — Vite 6 + Svelte 5 (Runes) + Tailwind CSS v4 -> outputs 3 .gitignored files ke src/Haspra.Host/wwwroot/
├── _prototypes/
│   ├── haspra-dashboard-v2.html          # Prototype interaktif Admin Dashboard 100% offline (juga jadi website/static/demo.html)
│   └── haspra-website-v1.html            # Prototype acuan landing page & portal docs bilingual EN/ID
├── docs/
│   ├── en/installation-and-usage.md      # Panduan instalasi & pemakaian (English)
│   ├── id/installation-and-usage.md      # Panduan instalasi & pemakaian (Bahasa Indonesia)
│   ├── Haspra Specification.md           # Arsitektur master, VSA/CQRS, DB-First SQLite, security gates, OAuth 2.1, kontrak MCP & Admin API
│   ├── Haspra Prototype Documentation.md # Design system, branding Opsi B, simulator & kontrak HaspraClient
│   └── phases/                           # Pecahan rencana implementasi eksekusi per fase
│       ├── phase-0-prototype-and-contracts.md
│       ├── phase-1-foundation-security-readonly.md
│       ├── phase-2-write-guardrails-approval-oauth.md
│       └── phase-3-embedded-ui-and-packaging.md
├── website/                              # Portal landing & docs bilingual EN/ID terisolasi (SvelteKit 2 + Svelte 5 + Tailwind v4 + MDsveX + adapter-static)
├── src/
│   ├── Haspra.Host/                      # Thin host: Dual-port Kestrel (:5100/:5101), MCP & OAuth 2.1 & Admin Minimal API -> IMediator.Send(...), CSRF/Host/CSP/CORP middleware, SSE hub, EmbeddedResource wwwroot/{index.html,css/app.css,js/app.js} + 2-asset /admin/assets/*, DI composition root
│   ├── Haspra.WinHost/                   # Thin native WinExe ('haspraw.exe') background host untuk Windows tanpa console/conhost; mereferensikan Haspra.Host saja
│   ├── Haspra.Core/
│   │   ├── Common/                       # Result<T>, HaspraError, IHaspraPathProvider, Options Validator (IValidateOptions)
│   │   ├── Mediator/                     # Custom CQRS Mediator (IMediator, IRequest<T>, IRequestHandler<TReq,TRes>, IPipelineBehavior) + Behaviors (Logging, FluentValidation, SecurityGate, Audit)
│   │   ├── Data/                         # EF Core HaspraDbContext (SQLite WAL), SqlitePragmaConnectionInterceptor, Entities (WorkspaceEntity, AuditEntryEntity), DbFirstSchemaInitializer + Sql/schema.sql (idempotent, tanpa EF migrations)
│   │   └── Features/                     # Vertical Slices (Command/Query + FluentValidator + Handler + DTO per fitur)
│   │       ├── McpTools/                 # ListWorkspaces, BatchSearch, QuickOutline, ReadSlices, GitStatusDiff, LoadSdlcContext, ApplyEdits, RunChecks
│   │       ├── Approvals/                # ResolveApproval, ApprovalGateService, SessionRuleStore (in-memory), LoopBreaker
│   │       ├── Workspaces/               # GetWorkspaces, CreateWorkspace, UpdateWorkspace, DeleteWorkspace
│   │       ├── Security/                 # SetAutoApprove, SetPaused, DismissLoopBreaker, RotateOAuthSecret, RevokePreviousOAuthSecret, RevokeOAuthSessions, RotateToken, RevokePreviousToken
│   │       ├── Processes/                # GetActiveProcesses, KillProcess
│   │       └── Audit/                    # GetBootstrapState, GetAuditLogs, ExportAuditJsonl
│   ├── Haspra.Security/                  # WorkspacePathGuard (Windows ADS/device & macOS /private symlink guard), nested .gitignore compiler, Hard Secret Denylist, OutputRedactor, BearerTokenAuthService, OAuth21Service, ISecretProtector (DPAPI / Unix 0600), SdlcGuardrailBridge
│   └── Haspra.Execution/                 # AtomicEditEngine (SHA-256 TOCTOU lock + SemaphoreSlim), CodeSearchEngine (rg + fallback), OutlineExtractor, GitContextService, ControlledProcessRunner, IProcessGuard (WindowsJobObject / POSIX ProcessTree), SpillCacheStore
└── tests/
    └── Haspra.Tests/                     # xUnit: path escape, Windows ADS/macOS symlink, secret denylist, DNS-rebinding/CSRF, Mediator pipeline & FluentValidation, SQLite WAL DB-First init, TOCTOU, approval state machine, loop breaker, guardrail bridge, atomic edits
```

### Arah Dependency Project (Zero Circular Dependency)
- **`Haspra.Core`** *(leaf domain/VSA/data core)*: **Tidak boleh** mereferensikan `Haspra.Security` maupun `Haspra.Execution`. Mendefinisikan seluruh kontrak interface (`IWorkspacePathGuard`, `ISecretProtector`, `IBearerTokenAuthService`, `ISdlcGuardrailBridge`, `IOutputRedactor`, `IAtomicEditEngine`, `ICodeSearchEngine`, `IOutlineExtractor`, `IGitContextService`, `IControlledProcessRunner`, `IProcessGuard`, `ISpillCacheStore`, `IHaspraEventBroadcaster`), `Result<T>`, `HaspraDbContext`, dan semua slice `Features/*`.
- **`Haspra.Security`** → hanya mereferensikan `Haspra.Core`.
- **`Haspra.Execution`** → hanya mereferensikan `Haspra.Core` (mengonsumsi `IWorkspacePathGuard` & `IOutputRedactor` lewat DI).
- **`Haspra.Host`** *(composition root)* → mereferensikan `Haspra.Core`, `Haspra.Security`, dan `Haspra.Execution` untuk registrasi DI & endpoint mapping.
- **`Haspra.WinHost`** *(Windows GUI background host)* → hanya mereferensikan `Haspra.Host`.
- **`Haspra.Tests`** → mereferensikan project core & host untuk unit & integration testing.

### Pola Arsitektur Inti (`Haspra.Core`)
1. **Custom CQRS Mediator & Urutan Pipeline Behaviors:**
   - Seluruh endpoint Admin REST (`/admin/api/*`) dan handler 8 MCP tools di `Haspra.Host` bersifat tipis (*thin adapter*): memetakan input ke Command/Query, lalu memanggil `IMediator.SendAsync(request, ct)`.
   - **Batas Auth vs Mediator:** Gate 1 **Bearer Token Auth** dieksekusi di **HTTP Middleware / Authentication layer `:5100`** sebelum MCP JSON-RPC masuk ke tool handler (mengembalikan HTTP `401` dan mencatat `AUTH_INVALID` ke audit). Gate 1 **Pause Switch** + **Gate 2–4** dieksekusi oleh `SecurityGateBehavior` di dalam pipeline Mediator.
   - Urutan registrasi DI `IPipelineBehavior<TRequest, TResponse>` (`Logging → Audit (post-execution unwind) → Validation → SecurityGate → Handler`, sehingga penolakan Gate 1–2 tetap teraudit saat *unwind*):
     1. **`LoggingBehavior` (outer):** Logging terstruktur via `Microsoft.Extensions.Logging` (durasi, `RequestId` bersama via `IHaspraRequestContext`, nama slice, status `Success`/`Failure`, tanpa pernah mencatat raw token/secret).
     2. **`AuditBehavior` (post-execution unwind):** Menjalankan pencatatan hasil akhir (`ALLOWED` maupun `BLOCKED` dari Gate 1–2) ke SQLite `audit_entries` (EF Core) + broadcast SSE `audit_entry` (`AuditEntryDto`) ke Admin UI saat pipeline kembali (*unwind*).
     3. **`ValidationBehavior`:** Menjalankan seluruh `IValidator<TRequest>` (**FluentValidation**) secara otomatis; kegagalan validasi langsung mengembalikan `Result<T>.Failure(HaspraError)` (tidak melempar exception).
     4. **`SecurityGateBehavior`:** Khusus request yang mengimplementasi marker `IMcpToolRequest` (Read-Only & `apply_edits(dryRun: true)` → Gate 1 Pause + Gate 2; Mutasi/Eksekusi `IMutatingMcpRequest` → Gate 1 Pause + Gate 2–4 lengkap termasuk `ApprovalGateService`, `SessionRuleStore`, `LoopBreaker`).
     5. **`IRequestHandler<TRequest, TResponse>`:** Eksekusi slice inti dengan akses `IDbContextFactory<HaspraDbContext>` / abstraksi `Haspra.Execution`.
2. **Typed `Result<T>` & `HaspraError` (Zero Exception-as-Control-Flow):**
   - Semua kegagalan validasi, penolakan Gate 1–4, konflik `CONFLICT_MODIFIED_ON_DISK`, maupun pembatalan proses dikembalikan sebagai `Result<T>.Failure(new HaspraError(ErrorCode, Gate, Message, Retryable, ValidationErrors?))`.
   - Exception hanya dipakai untuk kondisi tak terduga (I/O crash, OOM) dan ditangkap oleh global boundary handler agar respons MCP/HTTP tetap terstruktur tanpa membocorkan stack trace.
3. **Hybrid Persistence: SQLite (WAL Mode) + EF Core / LINQ (DB-First):**
   - **Prinsip DB-First Mutlak:** Schema database didefinisikan secara eksplisit dan idempotent di `src/Haspra.Core/Data/Sql/schema.sql` (`CREATE TABLE IF NOT EXISTS`, `CREATE INDEX IF NOT EXISTS`, serta `PRAGMA user_version = 1` untuk evolusi skema deterministik di masa depan) dan dijalankan sekali saat startup oleh `DbFirstSchemaInitializer`. **Dilarang menggunakan `dotnet ef migrations` / EF Code-First migrations**.
   - **Concurrency EF Core & Per-Connection PRAGMA Interceptor:** Wajib registrasi **`AddDbContextFactory<HaspraDbContext>`** (bukan `DbContext` berumur panjang / shared) agar request MCP paralel, Admin REST, dan `AuditBehavior` tidak pernah memicu `InvalidOperationException`. Karena `PRAGMA busy_timeout`, `synchronous=NORMAL`, dan `foreign_keys=ON` di SQLite bersifat **per-koneksi** (hanya `journal_mode=WAL` yang persisten di header file DB), wajib mendaftarkan EF Core **`DbConnectionInterceptor` (`ConnectionOpenedAsync`)** agar setiap koneksi baru dari pool otomatis menerapkan ketiga PRAGMA tersebut.
   - **DDL Kanonik (`src/Haspra.Core/Data/Sql/schema.sql`):**

```sql
PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;
PRAGMA busy_timeout = 5000;
PRAGMA foreign_keys = ON;

CREATE TABLE IF NOT EXISTS workspaces (
    alias                   TEXT PRIMARY KEY NOT NULL,
    root_path               TEXT NOT NULL,
    enabled                 INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
    policy                  TEXT NOT NULL DEFAULT 'AskApprove' CHECK (policy IN ('AskApprove', 'ReadOnly')),
    auto_approve_override   TEXT NOT NULL DEFAULT 'FollowGlobal' CHECK (auto_approve_override IN ('FollowGlobal', 'AlwaysAsk', 'Safe')),
    protected_branches_json TEXT NOT NULL DEFAULT '["main","master","production"]',
    created_utc             TEXT NOT NULL,
    updated_utc             TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS audit_entries (
    id                      TEXT PRIMARY KEY NOT NULL,
    timestamp_utc           TEXT NOT NULL,
    request_id              TEXT NOT NULL,
    tool                    TEXT NOT NULL,
    workspace               TEXT NOT NULL,
    decision                TEXT NOT NULL CHECK (decision IN ('ALLOWED','APPROVED','SESSION','AUTO','REJECTED','BLOCKED')),
    gate                    INTEGER NOT NULL CHECK (gate BETWEEN 1 AND 5),
    error_code              TEXT NULL,
    duration_ms             INTEGER NOT NULL DEFAULT 0,
    summary                 TEXT NOT NULL,
    details_json            TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS ix_audit_entries_timestamp ON audit_entries (timestamp_utc DESC);
CREATE INDEX IF NOT EXISTS ix_audit_entries_workspace_ts ON audit_entries (workspace, timestamp_utc DESC);
CREATE INDEX IF NOT EXISTS ix_audit_entries_decision_ts ON audit_entries (decision, timestamp_utc DESC);

PRAGMA user_version = 1;
```

   - **Retensi Audit & Pembagian Data:**
     - **`haspra.db`:** `workspaces` (dimodifikasi live dari Tab 2 tanpa restart) dan `audit_entries` (auto-prune background harian: hapus baris `> 30` hari atau di luar `50.000` entri terbaru; `GET /admin/api/audit/export` men-stream query SQLite langsung ke `.jsonl`).
     - **`config.json`:** Pengaturan bootstrap startup (`McpPort`, `AdminPort`, `PublicMcpUrl`, `AllowedHosts`, `AllowedAdminHosts`, `SdlcBundlePath`, `ApprovalTimeoutSeconds`, `RunChecks`, `MaxRequestBodyBytes`, `SpillCache`, `LoopBreaker`) dan opsional `Workspaces` sebagai initial seed sekali jalan jika tabel `workspaces` masih kosong.
     - **`secrets.dat`:** Tetap terpisah dari SQLite, hanya menyimpan hash SHA-256 + fingerprint + grace expiry, terproteksi OS-native (`ISecretProtector`).
     - **In-Memory Only (Reset saat Restart):** `SessionRuleStore`, `ApprovalGateService` queue, `ActiveProcessRegistry`, dan `LoopBreaker` window sengaja tidak dipersist ke DB agar setiap boot dimulai dalam kondisi bersih & aman (`Auto-Approve = OFF`, `Session Rules = 0`).

---

## 3. Kontrak 8 MCP Tools, Spill Recovery & Error Codes

Semua tool menerima alias `workspace` (tidak pernah menerima path absolut bebas dari AI).

### Matriks Jalur Gerbang per Kategori Tool
- **Read-Only (Auto):** Tetap wajib melewati **Gate 1 (Auth + Pause Switch)**, **Gate 2 (Path Guard + Secret Denylist)**, dan dicatat di **Gate 5 Audit** (`ALLOWED` / `BLOCKED`), namun melewati Gate 3–4 tanpa prompt approval.
- **Mutasi & Eksekusi (`apply_edits`, `run_checks`):** Wajib melewati seluruh **Gate 1 → Gate 5** berurutan.

### Daftar 8 MCP Tools

| Tool | Kategori | Aksi & Batasan Inti |
| :--- | :--- | :--- |
| `list_workspaces` | Read-Only (Auto) | Mengembalikan daftar alias aktif (`enabled == true`), `policy` (`AskApprove` / `ReadOnly`), `autoApproveOverride`, branch Git saat ini, dan flag `isOnProtectedBranch`. |
| `batch_search` | Read-Only (Auto) | Pencarian multi-query (`rg` dengan `--no-follow`, atau fallback managed .NET yang melompati `FileAttributes.ReparsePoint` — **tidak pernah follow symlink** anti escape/loop) terfilter nested `.gitignore` (`depth <= 8`) dan hard secret denylist. Mengembalikan hasil ter-budget `8.8 KB UTF-8`. |
| `quick_outline` | Read-Only (Auto) | Ekstraksi peta simbol `[startLine, endLine]` untuk C#, TS/JS, Svelte, HTML/Razor, SQL, Python, JSON/YAML menggunakan **managed regex + brace/indent block scanner ringan** (nol dependensi Roslyn/Tree-sitter native agar binary tetap ramping & `< 20ms`/file). |
| `read_slices` | Read-Only (Auto) | Membaca potongan rentang baris spesifik per file dalam batas budget `8.8 KB UTF-8`. Juga mendukung parameter `spillId` (`{ spillId, startLine, endLine }`, validasi regex ketat `^sp_[0-9]{8}_[a-z0-9]{6,16}$`) untuk membaca lanjutan output spill secara aman tanpa path OS. |
| `git_status_diff` | Read-Only (Auto) | Menjalankan `git status -s` dan `git diff` (staged/unstaged/stat) khusus read-only dengan `ArgumentList` langsung dan selalu menyisipkan separator `--` sebelum argumen `path` (mencegah *flag injection*). |
| `load_sdlc_context` | Read-Only (Auto) | Memindai katalog artefak (`category: "catalog"`, mengembalikan daftar `agents`/`rules`/`skills` + `hasVerifyGate`) atau membaca on-demand `agents/*.md`, `rules/*.md`, maupun `skills/*/SKILL.md` dari `SdlcBundlePath` (hanya subdirektori allowlist tersebut; `name` opsional untuk `catalog` dan wajib lulus regex ketat `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$` tanpa `/`/`\`/`..` + cek containment canonical/symlink fail-closed; Silent Skip jika `SdlcBundlePath` kosong/tidak ada). Server MCP juga mengirim `ServerInstructions` bundle-agnostic saat `initialize`. |
| `apply_edits` | Mutasi (**Approval Gate**; `dryRun: true` = Read-Only) | Multi-file/multi-hunk atomik (`edit`, `create`, `overwrite`, `delete`, `dryRun`). Maks `50` file/batch, `50` hunk/file, `2 MiB`/file; tolak duplikat `path` dalam 1 batch & file biner (`NUL` byte pada 8 KB awal). Precondition: `create` wajib gagal jika file sudah ada (`FILE_ALREADY_EXISTS`); `edit`/`delete` wajib gagal jika file tidak ada (`FILE_NOT_FOUND`); `delete` menolak direktori (`DIRECTORY_DELETE_FORBIDDEN`). Hitung `BaseFileHash` (SHA-256) saat pre-check, validasi seluruh target unik, pertahankan CRLF/LF & UTF-8 BOM, commit via temp-file + atomic rename + **best-effort journaled rollback** bila file ke-N gagal commit. |
| `run_checks` | Eksekusi (**Approval Gate**) | Menjalankan command allowlist (`dotnet`, `npm`, `node`, `python`, `git` read-only) atau preset `verify_gate` (`verify-gate.mjs`) menggunakan `ProcessStartInfo.ArgumentList` tanpa shell wrapper (`UseShellExecute = false`), env tersanitasi, timeout default `120s` (maks `600s`), output buffer cap `2 MiB` (tail 50 baris untuk SSE), dan wajib lolos `SdlcGuardrailBridge`. |

### Skema Input/Output Kanonik 8 MCP Tools (`camelCase` JSON)

```ts
// 1. list_workspaces
interface ListWorkspacesInput {}
interface ListWorkspacesOutput {
  workspaces: { alias: string; policy: "AskApprove" | "ReadOnly"; autoApproveOverride: string; currentBranch: string | null; isOnProtectedBranch: boolean }[];
}

// 2. batch_search (rg jika tersedia di PATH; fallback managed .NET parallel scanner yang patuh nested .gitignore + secret denylist + skip file biner)
interface BatchSearchInput {
  workspace: string;
  queries: {
    type: "text" | "regex" | "glob";
    pattern: string;
    path?: string;                  // relatif terhadap workspace root
    caseSensitive?: boolean;        // default true
    contextLines?: number;          // 0..10, default 0
    maxResults?: number;            // 1..100, default 40
    outputMode?: "content" | "files_with_matches" | "count";
  }[];                              // 1..20 queries
}
interface BatchSearchOutput {
  results: { queryIndex: number; matches: string[]; matchCount: number }[];
  truncated: boolean;
  spillId?: string;
  totalLines?: number;
  totalBytes?: number;
}

// 3. quick_outline
interface QuickOutlineInput {
  workspace: string;
  paths: string[];                  // 1..30 path relatif
}
interface QuickOutlineOutput {
  files: { path: string; language: string; symbols: { name: string; kind: string; startLine: number; endLine: number }[] }[];
  truncated: boolean;
  spillId?: string;
}

// 4. read_slices (file slices XOR spillId pagination)
interface ReadSlicesInput {
  workspace?: string;               // wajib jika slices dipakai
  slices?: { path: string; startLine: number; endLine: number }[]; // 1..20 slices
  spillId?: string;                 // XOR slices; membaca file spill di <cache>/spills/
  startLine?: number;               // untuk spillId (1-based)
  endLine?: number;                 // untuk spillId (inclusive)
}
interface ReadSlicesOutput {
  chunks: { source: string; startLine: number; endLine: number; totalLines: number; content: string }[];
  truncated: boolean;
  spillId?: string;
}

// 5. git_status_diff (jika bukan repo Git -> error NOT_A_GIT_REPOSITORY)
interface GitStatusDiffInput {
  workspace: string;
  mode?: "status" | "diff_unstaged" | "diff_staged" | "diff_stat"; // default "status"
  path?: string;                    // opsional scope 1 file/folder relatif
}
interface GitStatusDiffOutput {
  branch: string | null;
  isOnProtectedBranch: boolean;
  output: string;
  truncated: boolean;
  spillId?: string;
}

// 6. load_sdlc_context (Silent Skip bila SdlcBundlePath kosong; category="catalog" untuk discovery dinamis)
interface LoadSdlcContextInput {
  category: "catalog" | "agent" | "rule" | "skill";
  name?: string;                    // wajib untuk agent/rule/skill; opsional untuk catalog
}
interface LoadSdlcContextOutput {
  status: "loaded" | "catalog" | "silent_skip";
  resolvedRelativePath?: string;
  content?: string;
  truncated?: boolean;
  spillId?: string;
  totalLines?: number;
  totalBytes?: number;
  hint?: string;
  agents?: string[];                // terisi saat status === "catalog"
  rules?: string[];                 // terisi saat status === "catalog"
  skills?: string[];                // terisi saat status === "catalog"
  hasVerifyGate?: boolean;          // terisi saat status === "catalog"
}

// 7. apply_edits (dryRun: true -> hanya Gate 1+2+Pre-Check, return preview diff tanpa menulis disk / tanpa Gate 4)
interface ApplyEditsInput {
  workspace: string;
  dryRun?: boolean;                 // default false
  edits: {
    path: string;                   // path relatif
    op: "edit" | "create" | "overwrite" | "delete";
    content?: string;               // wajib untuk create / overwrite
    hunks?: {                       // wajib untuk op === "edit" (1..50 hunk)
      target: string;               // exact match; ambigu tanpa bounds/replaceAll -> AMBIGUOUS_HUNK_TARGET
      replacement: string;
      startLine?: number;           // 1-based opsional untuk disambiguasi
      endLine?: number;
      replaceAll?: boolean;         // default false
    }[];
  }[];                              // 1..50 file
}
interface ApplyEditsOutput {
  applied: boolean;
  dryRun: boolean;
  decision: "ALLOWED" | "APPROVED" | "SESSION" | "AUTO";
  files: { path: string; op: string; additions: number; deletions: number; newFileHash?: string }[];
  diffPreview?: string;             // diisi saat dryRun: true (budget 8.8 KB)
}

// 8. run_checks (preset XOR executable+arguments)
interface RunChecksInput {
  workspace: string;
  preset?: "verify_gate";           // jalankan verify-gate.mjs terhadap workspace root
  presetFlags?: ("--skip-security" | "--strict")[];
  executable?: "dotnet" | "npm" | "node" | "python" | "git";
  arguments?: string[];             // diteruskan langsung ke ProcessStartInfo.ArgumentList
  cwd?: string;                     // subdirektori relatif di dalam workspace root (default ".")
  timeoutSeconds?: number;          // default 120, maks 600
}
interface RunChecksOutput {
  exitCode: number;
  timedOut: boolean;
  killedByUser: boolean;
  durationMs: number;
  stdout: string;                   // max 8.8 KB inline; selebihnya ke spillId (cap total capture 2 MiB)
  stderr: string;
  truncated: boolean;
  spillId?: string;
}
```

### Spill Cache & Output Secret Redaction
- **Budget Respons Read & Batas UTF-8 Aman:** Maksimal **8.8 KB UTF-8** per pemanggilan tool baca; pemotongan wajib berhenti pada batas baris / *UTF-8 rune boundary* yang valid (tidak pernah membelah karakter multi-byte/emoji). Output berlebih disimpan ke `<cache>/spills/<spillId>.txt` (Windows: `%LOCALAPPDATA%\Haspra\cache\spills\`, Linux: `~/.cache/haspra/spills/`, macOS: `~/Library/Caches/Haspra/spills/` dengan permission `0700`/`0600` di Unix), batas **2 MiB/file**, rotasi **FIFO 20 file**, dan otomatis dibersihkan saat graceful shutdown.
- **Format Spill Pointer:** Respons terpotong menyertakan `{ "truncated": true, "spillId": "sp_20261214_a1b2c3", "totalLines": 840, "totalBytes": 42190, "hint": "Use read_slices with spillId + startLine/endLine" }`.
- **Secret Output Redaction:** Sebelum mengirim respons MCP, menulis spill file, atau menyimpan entri ke SQLite `audit_entries` / export JSONL, `OutputRedactor` wajib menyamarkan (`[REDACTED]`) pola token `haspra_live_[A-Za-z0-9_-]+`, header `Authorization: Bearer ...`, dan blok private key (`-----BEGIN .* PRIVATE KEY-----`).

### Kode Error Terstruktur (MCP Tool Error Payload)
Semua penolakan dari `Result<T>.Failure(HaspraError)` **wajib dikembalikan melalui `CallToolResult { IsError = true, Content = [TextContentBlock(json)] }`** (bukan melempar unhandled JSON-RPC `-32603`) agar Gemini Web dapat membaca alasan penolakan & arahan koreksi user. Payload JSON: `{ "errorCode": "...", "gate": 1..5, "message": "...", "retryable": true|false }`:

| `errorCode` | Gate | Arti & Tindakan AI |
| :--- | :--- | :--- |
| `AUTH_INVALID` | 1 | Bearer token tidak valid atau sudah di-revoke (`401 Unauthorized`). |
| `HASPRA_PAUSED` | 1 | `Pause All Calls` sedang ON (`Haspra is paused by user`). Hentikan panggilan sampai user resume. |
| `PATH_ESCAPE` | 2 | Path keluar dari `RootPath`, symlink escape, UNC path, NTFS ADS, atau device name terlarang. |
| `SECRET_DENIED` | 2 | File/folder masuk Hard Secret Denylist atau `.git/**`. Tidak dapat di-override. |
| `WORKSPACE_READONLY` | 2 | Workspace berpolicy `ReadOnly`; seluruh `apply_edits` ditolak. |
| `PROTECTED_BRANCH` | 2 | HEAD Git berada di `ProtectedBranches` (`main`/`master`/`production`); mutasi diblokir. |
| `GUARDRAIL_BLOCKED` | 2 | Ditolak oleh `sdlc-guardrails.mjs` atau kebijakan interpreter/subcommand `run_checks`. |
| `GUARDRAIL_UNAVAILABLE` | 2 | *Fail-closed*: `sdlc-guardrails.mjs` / runtime Node error atau timeout saat `SdlcBundlePath` dikonfigurasi. |
| `LOOP_BREAKER_TRIPPED` | 3 | Loop Breaker aktif (`> 10` mutasi/60s atau `3x` gagal beruntun); `Auto-Approve` otomatis diturunkan ke `OFF` dan panggilan diarahkan ke Gate 4 manual. |
| `APPROVAL_REJECTED` | 4 | User menekan `Reject` (+ `reason` opsional sebagai arahan koreksi untuk AI). |
| `APPROVAL_TIMEOUT` | 4 | Tidak ada respons user hingga `ApprovalTimeoutSeconds` habis (*fail-closed*). |
| `APPROVAL_QUEUE_FULL` | 4 | Antrean manual mencapai batas `MaxPendingApprovals` (`20`); ditolak *fail-closed* (`retryable: true`). |
| `CLIENT_DISCONNECTED` | 4 | Koneksi/HTTP `CancellationToken` pemanggil terputus saat menunggu di Gate 4; kartu antrean dibersihkan otomatis. |
| `CONFLICT_MODIFIED_ON_DISK` | 5 | `BaseFileHash` file berubah di disk selama menunggu antrean Gate 4 (proteksi TOCTOU). AI harus baca ulang file sebelum mengajukan edit baru. |
| `FILE_ALREADY_EXISTS` | 4/5 | Operasi `apply_edits(op: "create")` menargetkan file yang sudah ada (gunakan `overwrite` bila ingin menimpa). |
| `FILE_NOT_FOUND` | 4/5 | Operasi `apply_edits(op: "edit" \| "delete")` menargetkan file yang tidak ada. |
| `DIRECTORY_DELETE_FORBIDDEN` | 2/4 | Operasi `apply_edits(op: "delete")` menargetkan direktori (hanya file tunggal yang diizinkan). |
| `ATOMIC_COMMIT_FAILED` | 5 | Kegagalan I/O saat commit multi-file (mis. file lock); rollback otomatis dijalankan untuk file sebelumnya dalam batch. |
| `BINARY_FILE_UNSUPPORTED` | 2/5 | File mengandung NUL byte (`0x00`) / non-UTF-8; ditolak pada `read_slices` & `apply_edits`. |
| `HUNK_TARGET_NOT_FOUND` | 4/5 | String `target` pada `apply_edits` tidak ditemukan pada file tujuan (validasi pre-check gagal atomik). |
| `AMBIGUOUS_HUNK_TARGET` | 4/5 | String `target` muncul > 1 kali tanpa `startLine`/`endLine` atau `replaceAll: true`. |
| `OVERLAPPING_HUNKS` | 4 | Dua atau lebih hunk pada file yang sama memiliki rentang target tumpang tindih. |
| `TOO_MANY_CONCURRENT_PROCESSES` | 5 | Jumlah proses `run_checks` aktif mencapai `MaxConcurrentProcesses` (`3`); `retryable: true`. |
| `NOT_A_GIT_REPOSITORY` | 5 | Workspace tidak memiliki folder `.git`; `git_status_diff` gagal non-fatal (`currentBranch = null` pada metadata workspace). |
| `VALIDATION_FAILED` | 1 | Input parameter gagal aturan `FluentValidation` (mis. alias/path/argumen kosong atau melampaui batas batch). |
| `PROCESS_KILLED` | 5 | Proses CLI dihentikan paksa oleh user lewat tombol `Force-Stop`, timeout `run_checks`, atau shutdown server. *(Catatan: `run_checks` mengembalikan hasil terstruktur `RunChecksOutput { killedByUser: true | timedOut: true }`; kode `PROCESS_KILLED` dipakai bila terminasi terjadi di luar runner.)* |
| `PAYLOAD_TOO_LARGE` | 1/5 | Request MCP melebihi `2 MiB` atau ukuran file edit melebihi `MaxEditFileBytes` (`2 MiB`). |

---

## 4. Pipeline 5 Gerbang Keamanan & `ApprovalGateService`

### Gate 1 — Auth & Pause Switch *(Berlaku untuk seluruh 8 MCP Tools)*
- Verifikasi Bearer Token menggunakan `CryptographicOperations.FixedTimeEquals` terhadap `ActiveTokenHash` (dan `PreviousTokenHash` bila masih dalam jendela *grace period* `PreviousTokenExpiresUtc > UtcNow`).
- Rate-limit kegagalan autentikasi per IP/koneksi dan catat event `BLOCKED` ke Audit Trail tanpa mencatat nilai token.
- Jika status `Pause All Calls = ON`, langsung tolak seluruh panggilan tool (termasuk read-only) dengan `HASPRA_PAUSED` (`Haspra is paused by user`) untuk memutus loop AI secara instan.

### Gate 2 — Hard Security Boundary *(Mutlak, tidak pernah bisa di-bypass Auto-Approve maupun Session Rules)*
- **Workspace Allowlist & Anti Path-Escape (`WorkspacePathGuard`):**
  - Normalisasi via `Path.GetFullPath`, resolusi seluruh segmen symlink/junction (`FileSystemInfo.ResolveLinkTarget(returnFinalTarget: true)`). Untuk target yang **belum ada** (`apply_edits(op: "create")`), wajib *walk up* ke direktori leluhur terdekat yang sudah ada dan memverifikasi setiap segmen parent tidak keluar dari canonical `RootPath` (termasuk kanonisasi symlink sistem macOS `/var` → `/private/var`, `/tmp` → `/private/tmp`).
  - Tolak `..`, UNC path (`\\server\share`), extended device prefix (`\\?\`, `\\.\`), drive root mentah (`C:\`, `/`), lintas drive root, serta jebakan khusus Windows: **NTFS Alternate Data Streams** (`:` pada segmen path), **reserved device names** (`CON`, `PRN`, `AUX`, `NUL`, `COM1`–`COM9`, `LPT1`–`LPT9`), dan trailing dot/space.
  - **Protected System & Self-Data Dir Denylist (pada registrasi Workspace CRUD):** Ekspansi Windows 8.3 short-path (`GetLongPathNameW`) sebelum evaluasi, lalu tolak registrasi `RootPath` yang menunjuk atau berada di dalam `HaspraDataDir`, `HaspraCacheDir`, `~/.ssh`, `~/.gnupg`, `~/.aws`, `C:\Windows`, `/etc`, `/proc`, `/sys`, atau `/dev`.
- **Hard Secret Denylist & `.git` Lock:**
  - Pencocokan **case-insensitive** (wajib di Windows/macOS) menolak baca maupun tulis pada setiap segmen path bernama `.git` (baik direktori `.git/` maupun file `.git` pada git worktree) serta pola kredensial: `.env*`, `*.key`, `*.pem`, `*.pfx`, `*.p12`, `*.jks`, `*.kdbx`, `id_rsa*`, `id_ed25519*`, `.npmrc`, `.pypirc`, `rclone.conf`, `appsettings.Secrets.json`, `secrets.dat`, `credentials.json`.
- **Workspace & Branch Lock:**
  - Tolak `apply_edits` jika `workspace.Enabled == false`, `workspace.Policy == "ReadOnly"`, atau HEAD Git aktif berada pada `ProtectedBranches` (`main`, `master`, `production`).
- **Command Allowlist, Interpreter Guard & `SdlcGuardrailBridge` (`run_checks`):**
  - Executable harus masuk allowlist (`dotnet`, `npm`, `node`, `python`, `git` read-only) atau preset `verify_gate`, dijalankan langsung via `ProcessStartInfo.ArgumentList` (`UseShellExecute = false`, tanpa `cmd.exe`/`powershell`/`sh -c`).
  - **Eksekusi `npm` Aman di Windows (Anti-BatBadBut CVE-2024-27980):** Karena di Windows `npm` adalah `npm.cmd` (bukan `.exe`), `ControlledProcessRunner` me-resolve `npm-cli.js` (`<node-dir>\node_modules\npm\bin\npm-cli.js`) lalu menjalankan `node.exe` langsung dengan `ArgumentList = ["<npm-cli.js>", ...args]` tanpa pernah memanggil `cmd.exe`.
  - **Anti-Bypass Interpreter, Package Runner & Git Flag Injection (Gate 2):**
    - **`git` (read-only non-content allowlist ketat):** Hanya mengizinkan subcommand `status`, `rev-parse`, `branch` (read-only flags seperti `--show-current`/`--list`), `merge-base`, dan `describe` (inspeksi diff & isi file wajib lewat tool khusus `git_status_diff`). Wajib menolak global/exec/file flags (`-c`, `-C`, `-O`/`-O*`, `--orderfile`, `--mailmap`, `--attr-source`, `--config-env`, `--git-dir`, `--work-tree`, `--exec-path`, `--ext-diff`, `--no-index`, `--output`, `--textconv`).
    - **`node`:** Blokir flag eksekusi/injeksi/profiler/config (`-e`/`--eval`, `-p`/`--print`, `-r`/`--require`, `-C`/`--conditions`, `--import`, `--input-type`, `--loader`, `--experimental-loader`, `--env-file*`, `--run`, `--test-reporter*`, `--inspect*`, `--diagnostic-dir`, `--report-directory`, `--report-filename`, `--cpu-prof-dir`, `--heap-prof-dir`, `--redirect-warnings`, `--openssl-config`, baik hyphen maupun underscore `_`, serta combined short flags seperti `-pe`).
    - **`python`:** Blokir `-c`, `-m`, combined short flags yang mengandung `c`/`m` (termasuk saat mengikuti `-W`/`-X` seperti `-uW ignore -c`), serta `-X pycache_prefix=...` / `-Xpycache_prefix=...`.
    - **`npm` & `dotnet` (strict allowlist):**
      - **`npm`:** Strict subcommand allowlist (tanpa `exec`/`npx`/`install`/`i`/`ci`/`rebuild`), tolak leading flag sebelum subcommand dan nopt abbreviation/single-dash bypass (`--node-options`, `--script-shell`, `--prefix`/`-C`, `--userconfig`, `--globalconfig`).
      - **`dotnet`:** Strict subcommand allowlist (`build`, `test`, `format`, `restore`, `clean`, `list`, `pack`, `publish` + standalone `--version`/`--info`/`--list-sdks`/`--list-runtimes`), tolak leading host flags, tolak total `@*.rsp` response files, `-t:`/`--target`, loader/config flags (`--test-adapter-path`, `--settings`, `-s*` pada `test`, `--configfile`, `--vstest-logger`, RunSettings `TestAdaptersPaths`/`DataCollectionRunSettings`), serta wajibkan strict allowlist properti MSBuild aman pada `-p:`/`-property:`/`-rp:`/`-restoreProperty:`.
    - **Generic Path & URI Guard (`ValidateCommandPathArguments`):** Blokir scheme `file:` di seluruh argumen, validasi nilai RHS pada `key=/path` dan seluruh switch colon/equals/attached-short `dotnet` (termasuk setelah `--`) melalui `WorkspacePathGuard`.
  - **Guardrail CLI (`SdlcGuardrailBridge` — Kontrak Terverifikasi terhadap `antigravity-sdlc`):**
    - **Auto-Resolusi Tri-Layout `SdlcBundlePath`:** Mendukung direktori flat (`<root>/hooks/sdlc-guardrails.mjs`, `<root>/scripts/verify-gate.mjs`, `<root>/rules/*.md`, `<root>/skills/*/SKILL.md`, `<root>/agents/*.md`), monorepo sumber (`<root>/plugins/antigravity-sdlc/...` + `<root>/agents/*.md`), dan instalasi Antigravity (`<root>/config/plugins/antigravity-sdlc/...` + `<root>/config/agents/*.md` atau `<root>/antigravity/agents/*.md`). Path UNC/device (`\\...`, `//...`) ditolak *fail-closed*. Jika `SdlcBundlePath` kosong → *Silent Skip* pada `load_sdlc_context` dan guardrail bridge; jika terkonfigurasi namun skrip/Node gagal → **fail-closed (`GUARDRAIL_UNAVAILABLE`)**.
    - **Eksekusi & Env Wajib:** Jalankan `node "<resolved-sdlc-guardrails.mjs>"` (`UseShellExecute = false`, timeout **`5s`**) dengan env **`SDLC_GUARDRAIL_FAIL_CLOSED=1`** (wajib agar stdin kosong/malformed selalu *fail-closed*).
    - **Payload Stdin JSON (dibaca oleh `extractCommand` & `extractCwd` pada `hooks/lib/parser.mjs`):**
      ```json
      { "cwd": "<resolvedWorkingDir>", "tool_input": { "CommandLine": "<executable> <quotedArguments>" } }
      ```
    - **Kontrak Output Stdout JSON:** `sdlc-guardrails.mjs` mengembalikan **exit code `0` baik untuk allow maupun deny**, dengan 1 baris JSON pada `stdout`:
      - Lolos: `{"decision":"allow"}`
      - Ditolak: `{"decision":"deny","reason":"[SDLC Guardrail] ..."}` → Haspra memetakan ke `GUARDRAIL_BLOCKED` beserta `reason`.
      - Jika proses gagal start, timeout `5s`, exit code `!= 0`, atau `stdout` bukan JSON valid dengan `decision === "allow"` → *fail-closed* `GUARDRAIL_UNAVAILABLE`.
    - **Preset `verify_gate`:** Menjalankan `node "<resolved-verify-gate.mjs>" --target-dir "<workspace.RootPath>" --no-custom-commands [--skip-security] [--strict]` (exit code `0` = PASS, `1` = FAIL; `--no-custom-commands` mencegah eksekusi `customVerifyCommands` dari `.antigravity-sdlc.json` repo target pada runner remote).
  - **Subprocess Environment Sanitization:** Hapus variabel env sensitif host (`HASPRA_*`, `AWS_*`, `AZURE_*`, `GITHUB_TOKEN`, `OPENAI_*`, `GEMINI_*`, `CLOUDFLARE_*`, dll.) sebelum menjalankan proses anak.

### Gate 3 — Fast-Path Policy, Precedence, `SessionRuleStore` Grammar & Loop Breaker
- **Urutan Prioritas (Precedence) Evaluasi Mutasi/Eksekusi:**
  1. `Pause All Calls == ON` → Tolak di Gate 1.
  2. `Gate 2 Hard Security Boundary` → Tolak keras (`BLOCKED`).
  3. `Workspace.Policy == ReadOnly` (untuk `apply_edits`) → Tolak di Gate 2.
  4. `SessionRuleStore` → Jika cocok dengan pola `Approve for Session` aktif di memori (yang secara sadar dibuat user pada sesi ini), langsung lolos (`SESSION`).
     - **Grammar Pencocokan `SessionRuleStore`:**
       - `dir:<relative-prefix>/*` (tool `apply_edits`): mencocokkan file secara rekursif di bawah `<relative-prefix>/` pada workspace yang sama. Untuk batch multi-file, **SELURUH** file dalam batch wajib cocok dengan minimal 1 rule aktif, **tidak mengandung operasi `delete`**, dan **tidak menyentuh file build/manifest berisiko tinggi** (`*.csproj`, `*.fsproj`, `*.vbproj`, `*.props`, `*.targets`, `package.json`, `nuget.config`, `global.json`, `dotnet-tools.json`, `.antigravity-sdlc.json`).
       - `workspace:*` (tool `apply_edits`): mencocokkan semua `edit`/`create`/`overwrite` (tetap mengecualikan `delete` dan file build/manifest berisiko tinggi) pada workspace tersebut.
       - `cmd:<executable> <subcommand>` (tool `run_checks`, mis. `cmd:dotnet test`, `cmd:npm run build`, `cmd:npm run-script build`, atau `cmd:verify_gate`): mencocokkan `executable` + prefix subcommand/script yang sama pada workspace tersebut (tetap setelah lolos Gate 2; bare `cmd:npm run` / `cmd:npm run-script` ditolak).
  5. `Workspace.AutoApproveOverride` → Jika `"AlwaysAsk"`, paksa masuk Gate 4 manual (mengabaikan Global `Safe`/`Full`); jika `"Safe"`, batasi maksimal di level `Safe`; jika `"FollowGlobal"`, warisi Global Auto-Approve.
  6. `Effective Auto-Approve Mode` (default saat boot selalu `OFF`):
     - **`Auto-Approve (Safe)`:** Otomatis menyetujui `apply_edits` (`edit`, `create`, `overwrite` non-manifest) dan `run_checks` **safe allowlist** (`dotnet build`, `dotnet test` tanpa `--`/override MSBuild, `dotnet format --verify-no-changes` tanpa `--report`/`--binarylog`/override, `npm run|run-script check|lint|test|build`, `npm test`, preset `verify_gate`). Aksi `delete`, edit file build/manifest (`*.csproj`, `*.fsproj`, `*.vbproj`, `*.props`, `*.targets`, `package.json`, `nuget.config`, `global.json`, `dotnet-tools.json`, `.antigravity-sdlc.json`), dan command CLI non-standar (termasuk skrip `node`/`python` bebas) **tetap wajib dilempar ke Gate 4** dengan chip peringatan `High Risk` (Approve Once only).
     - **`Auto-Approve (Full)`:** Otomatis menyetujui seluruh aksi yang lolos Gate 2 (termasuk `delete` dan command non-standar yang diizinkan Gate 2).
- **Auto-Pause Loop Breaker:**
  - Menggunakan *sliding window* **60 detik** untuk total mutasi/eksekusi (`MaxMutationsPerMinute: 10`), serta penghitung kegagalan beruntun per kunci ternormalisasi `(workspaceAlias, tool, normalizedActionKey)` — mencakup baik `run_checks` (`executable + arguments`) maupun `apply_edits` (daftar path target terurut, mis. 3x gagal hunk yang sama) (`MaxConsecutiveFailures: 3`; reset ke `0` saat aksi sukses atau saat user dismiss/ubah mode).
  - Jika ambang batas terlampaui saat `Auto-Approve` aktif, Haspra otomatis menurunkan Global `Auto-Approve` ke `OFF`, memancarkan SSE `mode_changed` + `audit_entry`, dan mengarahkan panggilan berikutnya ke Gate 4 manual.

### Gate 4 — Manual Approval Queue & TOCTOU Pre-Check
- **Batas Antrean DoS (`MaxPendingApprovals = 20`):** Jika jumlah antrean pending aktif sudah mencapai batas, permintaan baru langsung ditolak *fail-closed* dengan `APPROVAL_QUEUE_FULL` (`retryable: true`).
- Sebelum masuk antrean Gate 4, `apply_edits` menjalankan **Atomic Pre-Check** di memori (normalisasi `CRLF`→`LF` saat pencocokan target, evaluasi span multi-hunk terhadap baris asli + tolak tumpang tindih `OVERLAPPING_HUNKS`, dan hitung `BaseFileHash` SHA-256 setiap file target).
- Tahan eksekusi menggunakan `TaskCompletionSource<ApprovalDecision>` (default timeout **75 detik**).
- **Anti Ghost Approval (`CancellationToken`):** Daftarkan `cancellationToken.Register(...)` dari request HTTP/MCP; jika client/tunnel memutus koneksi sebelum user mengklik keputusan, segera batalkan `TaskCompletionSource`, hapus kartu dari antrean, pancarkan SSE `approval_resolved` (`decision: "cancelled"`), dan catat `CLIENT_DISCONNECTED` di Audit Trail.
- Kirim sinyal MCP `notifications/progress` setiap **10 detik** agar HTTPS tunnel tidak memutus koneksi saat menunggu klik user, sekaligus pancarkan SSE `approval_heartbeat` ke Admin UI.
- Jika timer habis → **Auto-Reject (*fail-closed*, `APPROVAL_TIMEOUT`)**.
- Pilihan keputusan user di Admin UI:
  1. **Approve Once (`once`):** Izinkan hanya aksi ini.
  2. **Approve for Session (`session`):** Izinkan pola aksi ini (`sessionScope`, mis. `dir:src/MyApp.UI/*`, `workspace:*`, atau `cmd:dotnet test`) di memori selama sesi runtime server aktif.
  3. **Reject (`reject` + `reason` opsional):** Batalkan aksi dan kirim alasan penolakan ke Gemini Web sebagai koreksi langsung.

### Gate 5 — Controlled Execution, Concurrency & Graceful Shutdown
- **Per-Workspace Write Lock & Re-Verifikasi TOCTOU:** `apply_edits` mengambil `SemaphoreSlim` per workspace, memverifikasi ulang `WorkspacePathGuard` (anti symlink-swap) dan mencocokkan ulang `BaseFileHash` SHA-256 file di disk. Jika file berubah selama menunggu di Gate 4 → batalkan aman (`CONFLICT_MODIFIED_ON_DISK`) tanpa menimpa perubahan lokal.
- **Penulisan Atomik, Normalisasi Line Ending & Multi-File Rollback (`AtomicEditEngine`):**
  - Untuk `create`, pastikan seluruh segmen parent directory yang dibuat baru lulus cek symlink `WorkspacePathGuard`.
  - Lakukan pencocokan hunk pada buffer ternormalisasi `\n` (sehingga payload `LF` dari LLM selalu cocok dengan file `CRLF` Windows), terapkan multi-hunk dalam urutan **offset menurun (bawah ke atas)**, lalu re-encode hasil ke line ending asli (`CRLF`/`LF`) & UTF-8 BOM asli.
  - Simpan salinan backup sementara untuk setiap file yang akan diubah/dihapus dalam batch, tulis konten baru ke temp-file di direktori target (volume yang sama), lalu lakukan atomic rename (`File.Move(..., overwrite: true)`).
  - Bila terjadi kegagalan I/O (`IOException` / file lock) pada file ke-N dalam batch multi-file, jalankan **best-effort journaled rollback** mengembalikan file `1..N-1` dari backup sementara, bersihkan seluruh temp-file, dan kembalikan `ATOMIC_COMMIT_FAILED`.
- **Proteksi Anti-Zombie, Non-Interactive Stdin & Cap Konkurensi (`ControlledProcessRunner` + `IProcessGuard`):**
  - Batasi maksimal **`MaxConcurrentProcesses = 3`** proses CLI paralel (`TOO_MANY_CONCURRENT_PROCESSES` bila terlampaui).
  - Set `RedirectStandardInput = true` lalu langsung panggil `process.StandardInput.Close()` setelah start agar prompt interaktif `[y/N]` tidak pernah menggantung proses hingga timeout.
  - **Windows:** Buat **1 `WindowsJobObject` terpisah per proses anak** (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`), sehingga **Force-Stop** pada PID A (`TerminateJobObject` + `CloseHandle`) hanya membunuh pohon proses PID A tanpa mengganggu PID B, sekaligus menjamin nol zombie bila `haspra.exe` crash.
  - **Linux & macOS (POSIX):** Terminasi seluruh pohon proses per PID via `Process.Kill(entireProcessTree: true)` + POSIX process group cleanup.
- **Registry & Force-Stop:** Daftarkan proses aktif ke `ActiveProcessRegistry` agar bisa dihentikan dalam 1 klik lewat tombol **Force-Stop** (`POST /admin/api/processes/{pid}/kill`).
- **Audit Trail (`AuditBehavior` + SQLite WAL):** Rekam seluruh metadata ter-redaksi (`id`, `timestampUtc`, `requestId`, `tool`, `workspace`, `decision`, `gate`, `errorCode`, `durationMs`, `summary`, `details`) ke tabel `audit_entries` di `haspra.db` (EF Core) dan pancarkan real-time ke SSE Admin UI (dengan caching ringan 200 entri terbaru untuk bootstrap instan).
- **Graceful Shutdown (`SIGTERM` / `SIGINT`):** Saat proses Haspra berhenti: (1) tolak seluruh pending approval di Gate 4, (2) hentikan semua proses aktif di `ActiveProcessRegistry`, (3) checkpoint/tutup koneksi SQLite WAL dengan bersih, (4) bersihkan `<cache>/spills/`.

---

## 5. Konfigurasi, Penyimpanan Kredensial, Matriks Lintas-OS & Packaging

### Matriks Dukungan Lintas-OS (Windows, Linux & macOS-Ready)

Seluruh abstraksi OS dipisahkan lewat 3 interface kecil (`IHaspraPathProvider`, `ISecretProtector`, `IProcessGuard`) sehingga 1 codebase `.NET 10` bisa langsung di-build untuk Windows, Linux, maupun **macOS (Apple Silicon & Intel)** tanpa modifikasi core.

| Aspek | Windows (`win-x64`) | Linux (`linux-x64`) | macOS (`osx-arm64` / `osx-x64`) |
| :--- | :--- | :--- | :--- |
| **Data Dir (`config.json`, `haspra.db`, `secrets.dat`)** | `%LOCALAPPDATA%\Haspra\` | `~/.config/haspra/` (`0700`; file DB/config/secrets `0600`) | `~/Library/Application Support/Haspra/` (`0700`; file `0600`) |
| **Spill Cache Dir** | `%LOCALAPPDATA%\Haspra\cache\spills\` | `~/.cache/haspra/spills/` (`0700`) | `~/Library/Caches/Haspra/spills/` (`0700`) |
| **Proteksi `secrets.dat` (`ISecretProtector`)** | **Windows DPAPI** (`ProtectedData`, `CurrentUser`) | POSIX file mode **`0600`** (`File.SetUnixFileMode`) | POSIX file mode **`0600`** *(ekstensibel ke macOS Keychain via `ISecretProtector`)* |
| **Process Guard (`IProcessGuard`)** | `WindowsJobObject` (`KILL_ON_JOB_CLOSE`) | `POSIX ProcessTree` (`Process.Kill(entireProcessTree: true)`) | `POSIX ProcessTree` (`Process.Kill(entireProcessTree: true)`) |
| **Path & Symlink Guard** | Case-insensitive + blokir NTFS ADS (`:`), device names (`CON`, `NUL`, dll.), UNC `\\` | Case-sensitive + resolusi symlink | Case-insensitive default (APFS) + kanonisasi symlink `/var`→`/private/var`, `/tmp`→`/private/tmp` |
| **Signing / Runtime Notes** | Unpacked bundle (`haspra.exe` CLI + `haspraw.exe` WinExe + runtime DLL, zero `%TEMP%` self-extract) | Single-file `haspra` (`chmod +x`, cocok `systemd`) | Single-file `haspra` (build lokal ad-hoc signed otomatis; distribusi publik perlu `codesign` + Apple notarization atau `xattr -d com.apple.quarantine` untuk dev internal) |

### Profil Publish Binary `.NET 10` (Platform-Split Self-Contained, Non-AOT)
- **Windows (`win-x64` — Unpacked Multi-File Bundle, AV-Clean):**
  - `<SelfContained>true</SelfContained>`, `<PublishSingleFile>false</PublishSingleFile>`, `<IncludeNativeLibrariesForSelfExtract>false</IncludeNativeLibrariesForSelfExtract>`, `<EnableCompressionInSingleFile>false</EnableCompressionInSingleFile>`, `<IsTransformWebConfigDisabled>true</IsTransformWebConfigDisabled>` (dilengkapi PE VersionInfo metadata di `Directory.Build.props`).
  - Mempublish `src/Haspra.Host` (`haspra.exe` CLI) dan `src/Haspra.WinHost` (`haspraw.exe` native `WinExe` background daemon) ke satu direktori rilis (`haspra-win-x64-bundle.zip`) tanpa ekstraksi `%TEMP%` dan tanpa `wwwroot/`/`web.config`.
- **Linux & macOS (`linux-x64`, `osx-arm64`, `osx-x64` — Self-Contained Single-File):**
  - `<SelfContained>true</SelfContained>`, `<PublishSingleFile>true</PublishSingleFile>`, `<IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>`, `<EnableCompressionInSingleFile>true</EnableCompressionInSingleFile>` (membundel native `libe_sqlite3` dan seluruh `EmbeddedResource` Admin UI dalam 1 binary).
- Contoh perintah publish per platform:
  - `dotnet publish src/Haspra.Host -c Release -r win-x64 -o dist/win-x64` & `dotnet publish src/Haspra.WinHost -c Release -r win-x64 -o dist/win-x64`
  - `dotnet publish src/Haspra.Host -c Release -r linux-x64 -o dist/linux-x64`
  - `dotnet publish src/Haspra.Host -c Release -r osx-arm64 -o dist/osx-arm64` *(Apple Silicon M-series)* atau `-r osx-x64` *(Intel Mac)*

### `config.json` *(Bootstrap Config — Fail-Fast via `IValidateOptions` + `ValidateOnStart()`)*

> `Workspaces` pada `config.json` hanya berfungsi sebagai **initial seed** apabila tabel `workspaces` di `haspra.db` masih kosong saat startup pertama; mutasi selanjutnya melalui Admin Dashboard disimpan secara transaksional di SQLite (`haspra.db`). Perintah `haspra init` menghasilkan format flat JSON `camelCase` yang 100% kompatibel dengan contoh `PascalCase` di bawah karena binder `IConfiguration` bersifat *case-insensitive*.

```json
{
  "McpPort": 5100,
  "AdminPort": 5101,
  "PublicMcpUrl": "https://haspra.example.com/mcp",
  "AllowedHosts": ["127.0.0.1", "localhost", "haspra.example.com"],
  "AllowedOrigins": [],
  "AllowedAdminHosts": ["127.0.0.1:5101", "localhost:5101", "[::1]:5101"],
  "SdlcBundlePath": "~/.gemini",
  "ApprovalTimeoutSeconds": 75,
  "MaxPendingApprovals": 20,
  "MaxRequestBodyBytes": 2097152,
  "OAuth": {
    "AccessTokenTtlHours": 24,
    "RefreshTokenTtlDays": 30,
    "AuthorizeTimeoutSeconds": 120,
    "MaxPendingOAuthApprovals": 3,
    "AllowedRedirectUriPatterns": [
      "https://*.google.com/*",
      "https://*.googleusercontent.com/*",
      "http://127.0.0.1:*/*",
      "http://localhost:*/*"
    ]
  },
  "RunChecks": {
    "DefaultTimeoutSeconds": 120,
    "MaxTimeoutSeconds": 600,
    "MaxConcurrentProcesses": 3,
    "MaxCapturedOutputBytes": 2097152,
    "SseTailLines": 50
  },
  "SpillCache": {
    "MaxInlineBytes": 8800,
    "MaxFileBytes": 2097152,
    "MaxFiles": 20
  },
  "LoopBreaker": {
    "MaxMutationsPerMinute": 10,
    "MaxConsecutiveFailures": 3
  },
  "Workspaces": [
    {
      "Alias": "my-app",
      "RootPath": "C:\\Projects\\my-app",
      "Enabled": true,
      "Policy": "AskApprove",
      "AutoApproveOverride": "FollowGlobal",
      "ProtectedBranches": ["main", "master", "production"]
    }
  ]
}
```

### `secrets.dat` (OAuth 2.1 Client/Sessions & Static Bearer Token)
- **Semua kredensial rahasia tidak pernah disimpan dalam plaintext** — hanya SHA-256 hash & fingerprint yang disimpan dalam `secrets.dat` terproteksi OS-native (`ISecretProtector`):
  1. **OAuth 2.1 Client & Sessions (Gemini Web):** `OAuthClientId` (`haspra_client_<22-char>`), `ActiveClientSecretHash` + fingerprint, `PreviousClientSecretHash` + `PreviousClientSecretExpiresUtc` (untuk rotasi grace 10 menit), serta daftar `OAuthSessions[]` (hanya `AccessTokenHash` TTL 24 jam, `RefreshTokenHash` TTL 30 hari, `CreatedUtc`, `LastUsedUtc`, `RedirectHost`).
  2. **Static Personal Access Token (CLI / Cursor / Antigravity / curl):** Token 256-bit `haspra_live_<43-char-base64url>` (`ActiveTokenHash`, `ActiveTokenFingerprint`, `CreatedUtc`, `LastUsedUtc`, `PreviousTokenHash`, `PreviousTokenFingerprint`, `PreviousTokenExpiresUtc`).
- Proteksi file: **Windows DPAPI** (`ProtectedData`, `CurrentUser`) di Windows, dan permission **`0600`** di Linux & macOS (melalui abstraksi `ISecretProtector`, termasuk mode `0700` pada Data Dir serta `0600` pada `haspra.db` & `config.json`), selalu ditulis atomik via temp-file + rename.
- **Hot-Reload Token & Sinkronisasi CLI (Tanpa Bypass CSRF `:5101`):** CLI `haspra token rotate` selalu menulis `secrets.dat` secara atomik via `ISecretProtector`. Daemon memantau `secrets.dat` (`FileSystemWatcher` + cek `LastWriteTimeUtc` & reload otomatis saat hash miss) lalu langsung memperbarui cache token di RAM dan memancarkan SSE `token_status_changed` ke Admin UI tanpa restart.
- **Fail-Fast Corrupt `secrets.dat`:** Jika dekripsi DPAPI atau parsing JSON `secrets.dat` gagal (mis. file rusak atau dipindahkan dari user Windows lain), Haspra berhenti *fail-fast* dengan pesan instruksi eksplisit (`run 'haspra token rotate --mode revoke_now'`) dan **tidak pernah** menimpa `secrets.dat` secara diam-diam.
- Mode rotasi (berlaku untuk OAuth Client Secret maupun Static PAT):
  - `grace_10m`: Secret/token lama tetap valid selama 10 menit masa transisi tanpa downtime (dapat dihentikan lebih awal lewat tombol `Revoke Previous Now`).
  - `revoke_now`: Secret/token lama hangus seketika (`401 Unauthorized`).

### First-Run Bootstrap, Single-Instance Guard & Subcommand CLI
- **Single-Instance Fail-Fast:** Jika port `:5100` atau `:5101` sudah dipakai saat startup, Haspra berhenti *fail-fast* dengan pesan diagnostik jelas (`Port 5100/5101 already in use — another Haspra instance may already be running`) untuk mencegah double-instance.
- `haspra` — Menjalankan dual-port server (`:5100` & `:5101`). Pada run pertama bila `config.json`/`secrets.dat` belum ada, otomatis membuat config awal (`Workspaces: []`), menghasilkan **OAuth `Client ID` + `Client secret`** serta **Static PAT (`haspra_live_...`)**, dan mencetak plaintext secret/token **hanya sekali** ke terminal stdout.
- `haspra --version` / `haspra --help` — Mencetak versi rilis tertanam (`HaspraVersion.DisplayVersion`) atau daftar subcommand CLI.
- `haspra setup` — Wizard konfigurasi interaktif untuk `PublicMcpUrl`, `AllowedHosts`, Cloudflare Tunnel / reverse proxy, workspace awal, SDLC bundle (`~/.gemini` / clone repo / `SilentSkip`), dan bootstrap kredensial.
- `haspra init` — Menyiapkan direktori konfigurasi, `config.json`, dan token awal tanpa langsung membuka listener.
- `haspra check-config` — Menjalankan `ValidateOnStart()` secara *dry-run* (cek duplikasi alias, validasi path workspace, cek `SdlcBundlePath` & Node runtime).
- `haspra service install|uninstall|restart|status [--with-tunnel <id>] [--user] [--dry-run]` — Mengelola layanan latar belakang native lintas-OS (Windows Task Scheduler + `haspraw.exe` WinExe & shutdown kooperatif `EventWaitHandle`, Linux `systemd`, macOS `launchd`).
- `haspra update [--check] [--version vX.Y.Z] [--restart|--no-restart]` — Self-updater eksplisit terverifikasi SHA-256 terhadap `SHA256SUMS.txt` dengan swap atomik manifest-tracked di Windows dan auto-restart daemon.
- `haspra token rotate --mode grace_10m|revoke_now` — Rotasi token langsung dari terminal (berguna di Linux VPS via SSH).

---

## 6. Embedded Admin Dashboard & Kontrak REST/SSE API (`127.0.0.1:5101`)

### Struktur UI (Single-Page Zero-Build + 2 Tab)
Detail lengkap desain visual, interaksi, dan 7 skenario simulator ada di [Haspra Prototype Documentation.md](Haspra%20Prototype%20Documentation.md).
- **Bahasa Default UI:** **English (`<html lang="en">`)** — seluruh copy UI Admin Dashboard (label kontrol, banner status, empty state, pesan validasi, modal, tooltip, toast, dan pesan error user-facing dari Admin API) wajib berbahasa Inggris teknis yang ringkas dan konsisten.
1. **Header Controls:** Indikator status Haspra (`:5100`), selector `Auto-Approve (OFF / Safe / Full)` (banner amber saat ON + mini counter Loop Breaker), badge `Session Rules (N)` + drawer kontrol/reset, panic button merah **Pause All Calls**, dan Dark/Light theme toggle.
2. **Tab 1 — `Live Console`:**
   - **Pending Approvals:** Kartu approval (`apply_edits` multi-file unified diff + `BaseFileHash` & `run_checks` CLI inspection + guardrail chip) dengan countdown `75s`, heartbeat `10s`, input catatan opsional, dan tombol `Approve Once` / `Approve for Session` / `Reject`.
   - **Active Processes:** Daftar proses CLI berjalan + elapsed live timer + tail output + tombol **Force-Stop** per proses.
   - **Live Audit Trail:** Terminal real-time dengan search, status filter pills (`All`, `Allowed`, `Approved`, `Session`, `Auto`, `Rejected`, `Blocked`), expandable inline detail drawer, `Auto-Scroll`, `Export JSONL`, dan `Clear`.
3. **Tab 2 — `Workspaces & Security`:** CRUD Workspace Allowlist tanpa restart server (alias, root path, enabled toggle, policy, `AutoApproveOverride`, protected branches, runtime telemetry Git/`.gitignore`), panel read-only Gate 2 Hard Security Boundaries, serta kontrol **Bearer Token & Rotation** (`grace_10m`, `revoke_now`, `Revoke Previous Now`, One-Time Reveal Modal).

### Endpoint Admin API (`/admin/api/*`)

| Method & Route | Fungsi & Kontrak Payload (`camelCase` JSON) |
| :--- | :--- |
| `GET /admin/api/state` | Mengembalikan `BootstrapStateDto` (`host`, `mode`, `pendingApprovals`, `activeProcesses`, `sessionRules`, `workspaces`, `tokenStatus`, `hardGuardrails`, `auditLogs` maks. **200 entri terbaru** dari SQLite). Dipanggil saat load awal & SSE reconnect. |
| `GET /admin/api/stream` | SSE stream (`retry: 3000`, monotonic event `id:`, `: keepalive\n\n` tiap `15s`, mendukung `Last-Event-ID`). **Aturan Reconnect:** Jika koneksi baru atau `Last-Event-ID` usang/berasal dari sesi boot sebelumnya, server wajib otomatis mengirim `event: snapshot` pertama kali agar UI selalu tersinkronisasi. |
| `POST /admin/api/approvals/{id}/resolve` | Body `{ "decision": "once" \| "session" \| "reject", "sessionScope"?: string, "reason"?: string }`. Mengembalikan `200 OK` `{ "id", "status" }` atau `404`/`409` jika sudah expired/resolved. |
| `GET /admin/api/session-rules` | Daftar aturan `SessionRuleDto[]` in-memory aktif. |
| `DELETE /admin/api/session-rules/{id}` | Hapus 1 session rule spesifik. |
| `DELETE /admin/api/session-rules` | Hapus seluruh session rules (`Reset All`). *(Alias backward-compatible: `DELETE /admin/api/session-rules/all`)* |
| `POST /admin/api/controls/auto-approve` | Body `{ "mode": "off" \| "safe" \| "full" }`. Mengubah mode Global Auto-Approve (override per workspace `"FollowGlobal" \| "AlwaysAsk" \| "Safe"` dikelola lewat `PUT /admin/api/workspaces/{alias}`). |
| `POST /admin/api/controls/pause` | Body `{ "paused": boolean }`. Mengaktifkan/menonaktifkan Gate 1 Pause Switch secara instan. |
| `POST /admin/api/controls/loop-breaker/dismiss` | Mereset status `loopBreaker` (`triggered = false`, `reason = null`, `consecutiveFailures = 0`) di server dan memancarkan SSE `mode_changed` ke seluruh tab Admin UI. |
| `POST /admin/api/processes/{pid}/kill` | **Force-Stop** seluruh pohon proses CLI aktif (`WindowsJobObject` / `Process.Kill(true)`). |
| `GET /admin/api/workspaces` | Mengembalikan `WorkspaceDto[]` (config + runtime telemetry: `currentBranch`, `isOnProtectedBranch`, `gitignoreFileCount`, `gitignoreRuleCount`, `pathExists`). |
| `POST /admin/api/workspaces` | Tambah workspace baru (FluentValidation: alias unik `^[a-z0-9][a-z0-9-]{1,31}$`, `Directory.Exists(rootPath)` wajib benar (`400 PATH_NOT_FOUND`), tolak UNC/drive root/NTFS ADS/Protected System & Self-Data Dir) dan simpan ke SQLite `workspaces` tanpa restart. |
| `PUT /admin/api/workspaces/{alias}` | Update konfigurasi workspace spesifik (`rootPath` wajib `Directory.Exists`, `enabled`, `policy`, `autoApproveOverride`, `protectedBranches`) di SQLite tanpa restart. *(Opsional bulk: `PUT /admin/api/workspaces`)* |
| `DELETE /admin/api/workspaces/{alias}` | Hapus workspace dari tabel `workspaces` di SQLite tanpa restart. |
| `POST /admin/api/security/oauth/rotate-secret` | Body `{ "mode": "grace_10m" \| "revoke_now" }`; merotasi OAuth 2.1 `Client Secret` untuk Gemini Web dan mengembalikan `{ "clientId", "plaintextClientSecret": "haspra_secret_...", "mcpEndpointUrl", "tokenStatus": TokenStatusDto }` — plaintext hanya ditampilkan **sekali**. |
| `POST /admin/api/security/oauth/revoke-previous-secret` | Menghanguskan `PreviousClientSecretHash` seketika sebelum masa transisi 10 menit berakhir; memancarkan SSE `token_status_changed`. |
| `POST /admin/api/security/oauth/revoke-sessions` | Menghanguskan seluruh sesi OAuth aktif (`access_token` & `refresh_token`) seketika; memancarkan SSE `token_status_changed` + `audit_entry`. |
| `POST /admin/api/security/token/rotate` | Body `{ "mode": "grace_10m" \| "revoke_now" }`; merotasi Static Personal Access Token (CLI/Cursor/curl) dan mengembalikan `{ "plaintextToken": "haspra_live_...", "mcpEndpointUrl": "...", "tokenStatus": TokenStatusDto }` — plaintext hanya dikembalikan **sekali**. |
| `POST /admin/api/security/token/revoke-previous` | Menghanguskan `PreviousTokenHash` Static PAT seketika sebelum masa transisi 10 menit berakhir; memancarkan SSE `token_status_changed`. |
| `GET /admin/api/audit` | Query historis audit dari SQLite (`?limit=200&decision=...&workspace=...&q=...`), mengembalikan `AuditEntryDto[]`. |
| `GET /admin/api/audit/export` | Mengunduh log audit dari SQLite `audit_entries` dalam format `application/x-ndjson` (`.jsonl`). Catatan: tombol `Clear` di UI Live Audit Trail hanya membersihkan tampilan buffer lokal browser (tidak pernah menghapus baris audit di SQLite demi integritas jejak audit). |
| `POST /admin/api/settings/sdlc-bundle/validate` | Body `{ "path": string \| null }`; validasi *dry-run* `SdlcBundlePath` (menolak UNC/device/relative non-`~`), mengembalikan `SdlcBundleStatusDto` (`status`, `hasGuardrailsScript`, `hasVerifyGateScript`, `hasAgentsDir`, `hasRulesDir`, `hasSkillsDir`, `nodeAvailable`, `warning?`, `error?`). |
| `PUT /admin/api/settings/sdlc-bundle` | Body `{ "path": string \| null }`; memvalidasi & menerapkan `SdlcBundlePath` secara *live* tanpa restart, menulis atomik ke `config.json`, mencatat audit `admin_settings`, serta memancarkan SSE `audit_entry` + `host_updated`. |
| `GET /admin/api/settings/gemini-skill` | Mengembalikan template skill Gemini Web bundle-agnostic yang tertanam offline (`{ "skillName", "fileName", "markdown" }`) dari `EmbeddedSkillTemplateProvider` untuk tombol 1-klik **Copy Skill** / **Preview** di `:5101` (`404` di `:5100`, `403` pada `Sec-Fetch-Site: cross-site`). |

### Kontrak Error HTTP Admin API (`/admin/api/*`)
Semua respons error `4xx`/`5xx` dari `/admin/api/*` (validasi FluentValidation `400`, CSRF/Host ditolak `403`, tidak ditemukan `404`, konflik alias/approval expired `409`) mengembalikan JSON seragam yang cocok langsung dengan `LiveHaspraClient`:
```json
{
  "errorCode": "VALIDATION_FAILED",
  "message": "Alias must match ^[a-z0-9][a-z0-9-]{1,31}$",
  "validationErrors": { "alias": ["Alias must match ^[a-z0-9][a-z0-9-]{1,31}$"] }
}
```

### Kontrak DTO Kanonik (`System.Text.Json` Web Defaults — `camelCase`)

```ts
// Bootstrap Snapshot (GET /admin/api/state & SSE snapshot)
interface BootstrapStateDto {
  host: HostInfoDto;
  mode: SystemModeDto;
  pendingApprovals: PendingApprovalDto[];
  activeProcesses: ActiveProcessDto[];
  sessionRules: SessionRuleDto[];
  workspaces: WorkspaceDto[];
  tokenStatus: TokenStatusDto;
  hardGuardrails: string[];         // daftar pola Hard Secret Denylist aktif
  auditLogs: AuditEntryDto[];       // maks. 200 entri terbaru dari SQLite
}

// Host & Mode Snapshot
interface HostInfoDto {
  version: string;                  // "v1.0.0"
  osRid: "win-x64" | "linux-x64" | "osx-arm64" | "osx-x64";
  mcpPort: number;                  // 5100
  adminPort: number;                // 5101
  mcpPublicUrl: string;             // "https://haspra.example.com/mcp"
  allowedHosts: string[];           // ["127.0.0.1", "localhost", "haspra.example.com"]
  processGuardKind: "WindowsJobObject" | "LinuxProcessTree" | "MacOsProcessTree";
  tokenStorageKind: "Windows DPAPI (CurrentUser)" | "Linux File Mode 0600" | "macOS File Mode 0600";
  sdlcGuardrailStatus: "Linked" | "MissingScript" | "SilentSkip";
  sdlcBundlePath: string | null;
}

interface SystemModeDto {
  autoApproveMode: "off" | "safe" | "full";
  isPaused: boolean;
  loopBreaker: {
    triggered: boolean;
    reason: string | null;
    mutationsInWindow: number;
    maxMutationsPerMinute: number;
    consecutiveFailures: number;
    maxConsecutiveFailures: number;
    lastFailedCommand: string | null;
  };
}

// Gate 4 Pending Approval
interface PendingApprovalDto {
  id: string;
  requestId: string;
  tool: "apply_edits" | "run_checks" | "oauth_authorize";
  workspace: string;                // "oauth" untuk oauth_authorize
  branch: string;                   // "n/a" untuk oauth_authorize
  createdUtc: string;
  expiresUtc: string;
  timeoutSeconds: number;           // 75s untuk edit/CLI, 120s untuk oauth_authorize
  lastHeartbeatUtc: string;
  highRisk: boolean;
  highRiskReason: string | null;
  sessionScopeOptions: { scope: string; label: string }[]; // [] untuk oauth_authorize (tidak mendukung Approve for Session)
  // Varian 1: apply_edits
  editPayload?: {
    dominantOp: "EDIT" | "CREATE" | "OVERWRITE" | "DELETE";
    totalAdditions: number;
    totalDeletions: number;
    atomicPreCheckOk: boolean;
    files: {
      path: string;
      op: "EDIT" | "CREATE" | "OVERWRITE" | "DELETE";
      encoding: string;             // "UTF-8" | "UTF-8 BOM"
      lineEnding: "CRLF" | "LF";
      baseFileHash: string;         // "sha256:..."
      sizeBytes?: number;
      hunkCount: number;
      diffLines?: { type: "hunk" | "ctx" | "add" | "del"; oldNum?: number; newNum?: number; text: string }[];
      deletePreviewLines?: string[];
    }[];
  };
  // Varian 2: run_checks
  checkPayload?: {
    preset: string | null;          // "verify_gate" | null
    executable: string;
    arguments: string[];
    workingDir: string;
    guardrailStatus: "PASS";
    guardrailRulesChecked: string[];
  };
  // Varian 3: oauth_authorize (Manual-only, NEVER auto-approved)
  oauthPayload?: {
    clientId: string;               // "haspra_client_..."
    clientName: string;             // "Gemini Web (OAuth 2.1)"
    redirectHost: string;           // "gemini.google.com"
    redirectUri: string;
    scope: string;                  // "mcp:tools"
    pkceMethod: "S256";
    sourceIp: string;
    accessTokenTtlHours: number;    // 24
    refreshTokenTtlDays: number;    // 30
  };
}

// Active Process, Audit, Session Rule, Workspace, Token
interface ActiveProcessDto {
  pid: number;
  requestId: string;
  workspace: string;
  commandSummary: string;
  processGuard: string;
  startedUtc: string;
  status: "running" | "exited" | "killed";
  exitCode: number | null;
  tailLines: string[];
}

interface AuditEntryDto {
  id: string;
  timestampUtc: string;
  requestId: string;
  tool: string;
  workspace: string;
  decision: "ALLOWED" | "APPROVED" | "SESSION" | "AUTO" | "REJECTED" | "BLOCKED";
  gate: number;
  errorCode: string | null;
  durationMs: number;
  summary: string;
  details: {
    decisionReason: string;
    touchedFiles?: string[];
    outputBytes?: number;
    outputCapBytes?: number;
    spillId?: string | null;
    rejectReason?: string | null;
    command?: string | null;
  };
}

interface SessionRuleDto {
  id: string;
  tool: "apply_edits" | "run_checks";
  workspace: string;
  pattern: string;
  label: string;
  createdUtc: string;
  hitCount: number;
}

interface WorkspaceDto {
  alias: string;
  rootPath: string;
  enabled: boolean;
  policy: "AskApprove" | "ReadOnly";
  autoApproveOverride: "FollowGlobal" | "AlwaysAsk" | "Safe";
  protectedBranches: string[];
  // Runtime telemetry (read-only computed)
  currentBranch: string | null;
  isOnProtectedBranch: boolean;
  gitignoreFileCount: number;
  gitignoreRuleCount: number;
  pathExists: boolean;
}

interface TokenStatusDto {
  // Static Personal Access Token (CLI / Cursor / Antigravity / curl)
  activeFingerprint: string;
  createdUtc: string;
  lastUsedUtc: string | null;
  storageKind: string;
  previousFingerprint: string | null;
  previousExpiresUtc: string | null;
  // Built-In OAuth 2.1 + PKCE (Gemini Web Remote MCP Connector)
  oauth: {
    clientId: string;
    clientSecretFingerprint: string;
    clientSecretCreatedUtc: string;
    lastOAuthUsedUtc: string | null;
    activeSessionsCount: number;
    accessTokenTtlHours: number;    // 24
    refreshTokenTtlDays: number;    // 30
    previousClientSecretFingerprint: string | null;
    previousClientSecretExpiresUtc: string | null;
  };
}

// Kontrak Payload 11 Event SSE (GET /admin/api/stream)
interface SseEventPayloadMap {
  snapshot: BootstrapStateDto;
  pending_approval: PendingApprovalDto;
  approval_heartbeat: { id: string; lastHeartbeatUtc: string };
  approval_resolved: { id: string; decision: "once" | "session" | "reject" | "timeout" | "cancelled"; reason?: string | null };
  process_state: ActiveProcessDto;
  audit_entry: AuditEntryDto;
  mode_changed: SystemModeDto;
  session_rules_updated: SessionRuleDto[];
  workspaces_updated: WorkspaceDto[];
  token_status_changed: TokenStatusDto;
  host_updated: HostInfoDto;
}
```

---

## 7. Roadmap Implementasi & Acceptance Criteria (Terpecah per Fase)

Detail deliverables, checklist komponen, matriks xUnit, dan exit gate tiap fase dipisah ke folder `docs/phases/` agar setiap fase dapat dieksekusi terisolasi:

| Fase | Status | Fokus Utama | Dokumen Fase |
| :--- | :--- | :--- | :--- |
| **Fase 0** | **Selesai — Approved** | Architecture Spec Lock, OAuth 2.1 Design, Branding Opsi B & Interactive Prototype `v2` (`100%` offline, English-default) | [phase-0-prototype-and-contracts.md](phases/phase-0-prototype-and-contracts.md) |
| **Fase 1** | **Selesai — Verified** | Solution `Haspra.slnx` (VSA + Custom CQRS Mediator), SQLite WAL DB-First (`IDbContextFactory` + PRAGMA Interceptor), OS Abstractions, Dual-Port Kestrel + OAuth Discovery/Dual-Auth, Gate 1–2, & 6 Read-Only MCP Tools | [phase-1-foundation-security-readonly.md](phases/phase-1-foundation-security-readonly.md) |
| **Fase 2** | **Selesai — Verified** | `AtomicEditEngine` (TOCTOU + Rollback), `SdlcGuardrailBridge`, `ControlledProcessRunner` (`WindowsJobObject` / `npm-cli.js` / POSIX), Gate 3–5, `ApprovalGateService` (+ Opsi 1 OAuth 2.1 Consent), `SessionRuleStore`, `LoopBreaker`, & 18 Admin REST/SSE Endpoints | [phase-2-write-guardrails-approval-oauth.md](phases/phase-2-write-guardrails-approval-oauth.md) |
| **Fase 3** | **Selesai — Verified (`v1.0.0` Ready)** | Embedded Admin UI (`admin-ui/` Vite 6 + Svelte 5 + Tailwind v4 -> `EmbeddedResource` `wwwroot/{index.html,css/app.css,js/app.js}` via 2-asset `/admin/assets/*`, zero mock strings/AV-clean, `:5100` explicit route allowlist), E2E Gemini Web OAuth 2.1 via Tunnel, Cross-OS Packaging (`win-x64` unpacked bundle, `linux-x64`/`osx-arm64`/`osx-x64` single-file), `.github/workflows/ci.yml` & `release.yml`, & `README.md` | [phase-3-embedded-ui-and-packaging.md](phases/phase-3-embedded-ui-and-packaging.md) |
