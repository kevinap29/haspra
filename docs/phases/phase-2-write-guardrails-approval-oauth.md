# Fase 2 — Write Engine, Guardrails, Approval Gate, OAuth 2.1 Consent & Admin API

- **Status:** **Selesai — Verified**
- **Prasyarat:** [Fase 1](file:///d:/Kevin/www/haspra/docs/phases/phase-1-foundation-security-readonly.md) lulus 100% build & xUnit tests.
- **Referensi Kontrak Penuh:** [Haspra Specification.md](file:///d:/Kevin/www/haspra/docs/Haspra%20Specification.md) (Bagian 1, 3, 4, 5, 6).

---

## 1. Tujuan & Batasan Scope
Menghidupkan kemampuan mutasi file atomik (`apply_edits`), eksekusi CLI terkendali (`run_checks` + `SdlcGuardrailBridge`), seluruh mekanisme Gate 3–5 (`ApprovalGateService`, `SessionRuleStore`, `LoopBreaker`, `ActiveProcessRegistry`), alur **OAuth 2.1 + PKCE Opsi 1 (Local Dashboard Approval)** lengkap (`/oauth/authorize` + `/oauth/token` + `/oauth/revoke`), serta **18 endpoint Admin REST/SSE API** pada port `:5101`.

- **Masuk Scope Fase 2:** `AtomicEditEngine`, `SdlcGuardrailBridge`, `ControlledProcessRunner` + `IProcessGuard`, `ApprovalGateService`, `SessionRuleStore`, `LoopBreaker`, `OAuth21Service`, slice `ApplyEdits` & `RunChecks`, seluruh slice `Features/Approvals`, `Features/Workspaces`, `Features/Security`, `Features/Processes`, `Features/Audit`, SSE broadcaster (`GET /admin/api/stream`), CLI `haspra token rotate`, graceful shutdown, dan xUnit suite Fase 2.
- **Ditunda ke Fase 3:** Embedding `haspra-dashboard-v2.html` ke `wwwroot/index.html`, uji E2E browser + Gemini Web lewat Cloudflare Tunnel/Caddy, dan publish single-file binary lintas-OS.

---

## 2. Deliverables & Checklist Komponen

### A. `Haspra.Execution` — Atomic Edits & Controlled Process Runner
- [x] **`AtomicEditEngine`:**
  - Pre-check atomik di memori: batas `50` file/batch, `50` hunk/file, `2 MiB`/file, tolak duplikat `path`, tolak file biner (`BINARY_FILE_UNSUPPORTED`).
  - Precondition per `op`: `create` → `FILE_ALREADY_EXISTS` (cek symlink semua parent dir baru); `edit`/`delete` → `FILE_NOT_FOUND`; `delete` tolak folder (`DIRECTORY_DELETE_FORBIDDEN`).
  - Normalisasi `CRLF`→`LF` saat pencocokan exact hunk; evaluasi span terhadap snapshot 1-based asli; tolak `HUNK_TARGET_NOT_FOUND`, `AMBIGUOUS_HUNK_TARGET`, `OVERLAPPING_HUNKS`; terapkan urutan **bottom-to-top**; re-encode ke line ending (`CRLF`/`LF`) & UTF-8 BOM asli.
  - Hitung `BaseFileHash` (SHA-256) saat pre-check; pada Gate 5 ambil `SemaphoreSlim` per workspace, re-verifikasi `WorkspacePathGuard` + `BaseFileHash` (`CONFLICT_MODIFIED_ON_DISK` jika berubah di disk).
  - Commit via temp-file di direktori target + atomic `File.Move(..., overwrite: true)` dengan temp backup + **best-effort journaled rollback** (`ATOMIC_COMMIT_FAILED` bila file ke-N gagal commit).
  - `dryRun: true`: hanya Gate 1–2 + pre-check + return unified diff preview (tanpa menulis disk, tanpa Gate 4).
- [x] **`ControlledProcessRunner` & `IProcessGuard`:**
  - `UseShellExecute = false`, `ArgumentList` langsung, env scrubbing (`HASPRA_*`, `AWS_*`, `GITHUB_TOKEN`, `OPENAI_*`, `GEMINI_*`, `CLOUDFLARE_*`, dll.).
  - **Windows `npm` aman (anti BatBadBut):** resolve `<node-dir>\node_modules\npm\bin\npm-cli.js` lalu jalankan `node.exe` langsung (nol `cmd.exe`).
  - Segera tutup `StandardInput` (`RedirectStandardInput = true` → `Close()`) agar prompt interaktif tidak hang.
  - Cap `MaxConcurrentProcesses = 3` (`TOO_MANY_CONCURRENT_PROCESSES`), timeout default `120s` (maks `600s`), output buffer cap `2 MiB`, SSE tail `50` baris.
  - **Anti-Zombie per Proses:** Windows membuat **1 `WindowsJobObject` terpisah per proses anak** (`KILL_ON_JOB_CLOSE`, `TerminateJobObject` saat Force-Stop); Linux/macOS memakai `Process.Kill(entireProcessTree: true)` + POSIX process group cleanup.
  - `ActiveProcessRegistry`: tracking live PID, elapsed timer, streaming tail lines via SSE `process_state`, dan `Force-Stop`.

### B. `Haspra.Security` — Guardrail CLI Bridge & OAuth 2.1 Engine
- [x] **`SdlcGuardrailBridge`:**
  - Auto-resolusi dual-layout `SdlcBundlePath` (plugin terinstall `hooks/sdlc-guardrails.mjs` & `scripts/verify-gate.mjs` vs monorepo `plugins/antigravity-sdlc/...`).
  - Eksekusi `node "<resolved-sdlc-guardrails.mjs>"` (`timeout 5s`) dengan env wajib **`SDLC_GUARDRAIL_FAIL_CLOSED=1`** dan stdin JSON `{ "cwd", "tool_input": { "CommandLine" } }`.
  - Parse 1 baris stdout JSON (exit code `0` untuk allow & deny): `{"decision":"allow"}` vs `{"decision":"deny","reason":"..."}` → `GUARDRAIL_BLOCKED`; error/timeout/invalid JSON → *fail-closed* `GUARDRAIL_UNAVAILABLE`.
  - Preset `verify_gate`: `node "<resolved-verify-gate.mjs>" --target-dir "<RootPath>" [--skip-security] [--strict]`.
  - Anti-bypass Gate 2: allowlist subcommand `git` read-only + blokir `-c`/`--config-env`/`--git-dir`/`--work-tree`/`--exec-path`/`--ext-diff`/`--no-index`; blokir `node` (`-e/--eval/-p/--print/-r/--require/--import/--input-type`), `python` (`-c`, `-m`, `-uc`), `npm exec`/`npx`, `dotnet fsi`/`dotnet tool`.
- [x] **`OAuth21Service` (Opsi 1 — Local Dashboard Approval):**
  - `GET /oauth/authorize` + `GET /oauth/authorize/{reqId}/status`: validasi `client_id`, PKCE `S256` wajib, `redirect_uri` allowlist (`OAuth.AllowedRedirectUriPatterns`), rate-limit `5/60s`/IP, cap terpisah `MaxPendingOAuthApprovals = 3`, render halaman tunggu mandiri (cookie `HttpOnly; SameSite=Lax; Secure`, timeout `120s` *fail-closed*), antrekan kartu `oauth_authorize` ke `ApprovalGateService` (**tidak pernah auto-approve**).
  - Pada approve: terbitkan `authorization_code` 60s single-use terikat `(client_id, redirect_uri, code_challenge, scope)` → redirect browser kembali ke `redirect_uri?code=...&state=...`.
  - `POST /oauth/token`: `authorization_code` (verifikasi `client_id` + `client_secret` via `client_secret_post`/`client_secret_basic`, PKCE `S256` `SHA256(verifier) == challenge`) → `access_token` (`haspra_at_*`, **24 jam**) + `refresh_token` (`haspra_rt_*`, **30 hari**, *rotating* + replay detection); `grant_type=refresh_token`; `POST /oauth/revoke` (RFC 7009).
  - Semua hash client secret & session token disimpan terproteksi di `secrets.dat` via `ISecretProtector`.

### C. `Haspra.Core` — Gate 3–5 Services & Complete VSA Slices
- [x] **`ApprovalGateService`:** `TaskCompletionSource<ApprovalDecision>`, `MaxPendingApprovals = 20` (`APPROVAL_QUEUE_FULL`), timeout `75s` (`120s` untuk `oauth_authorize`) *fail-closed* (`APPROVAL_TIMEOUT`), `CancellationToken` registration anti ghost-approval (`CLIENT_DISCONNECTED`), heartbeat `10s` (MCP `IProgress<ProgressNotificationValue>` + SSE `approval_heartbeat`).
- [x] **`SessionRuleStore` (In-Memory):** Grammar `dir:<prefix>/*` (rekursif; multi-file wajib ALL match & nol `delete`), `workspace:*` (nol `delete`), `cmd:<exe> <subcmd>`; reset otomatis saat restart.
- [x] **`LoopBreaker` (In-Memory):** 60s sliding window `MaxMutationsPerMinute = 10` & consecutive failures `MaxConsecutiveFailures = 3` per `(workspaceAlias, tool, normalizedActionKey)` untuk `run_checks` & `apply_edits`; otomatis turunkan `Auto-Approve` ke `OFF` + emit `mode_changed` + audit `LOOP_BREAKER_TRIPPED`.
- [x] **Vertical Slices Lengkap (`Features/`):**
  - `McpTools/ApplyEdits`, `McpTools/RunChecks`.
  - `Approvals/ResolveApproval`.
  - `Workspaces/`: `GetWorkspaces` (incl. runtime Git branch & `.gitignore` counts), `CreateWorkspace` (wajib `Directory.Exists`), `UpdateWorkspace`, `DeleteWorkspace`.
 - `Security/`: `SetAutoApprove`, `SetPaused` *(endpoint dasar sudah aktif di Fase 1; di Fase 2 tambahkan SSE `mode_changed` broadcast)*, `DismissLoopBreaker`, `RotateOAuthSecret`, `RevokePreviousOAuthSecret`, `RevokeOAuthSessions`, `RotateToken`, `RevokePreviousToken`.
  - `Processes/`: `GetActiveProcesses`, `KillProcess`.
  - `Audit/`: `GetBootstrapState` (`BootstrapStateDto`, maks 200 `auditLogs` terbaru), `GetAuditLogs` (`?limit&decision&workspace&q`), `ExportAuditJsonl`, plus background retention pruner (`> 30` hari / `> 50.000` baris).

### D. `Haspra.Host` — Admin REST/SSE API, CLI Rotate & Graceful Shutdown
- [x] Petakan seluruh sisa **18 endpoint `/admin/api/*`** (melengkapi `GET /admin/api/health` & `POST /admin/api/controls/pause` dari Fase 1; semua tipis → `IMediator.SendAsync(...)` melalui pipeline `Logging → Audit (post-execution unwind) → Validation → SecurityGate → Handler`) + format error JSON seragam (`{ errorCode, message, validationErrors? }`).
- [x] SSE Hub `GET /admin/api/stream`: `retry: 3000`, monotonic event `id:`, `: keepalive\n\n` tiap `15s`, `Last-Event-ID` replay + otomatis kirim `event: snapshot` saat koneksi baru atau `Last-Event-ID` usang/boot lama.
- [x] CLI `haspra token rotate --mode grace_10m|revoke_now` (tulis atomik `secrets.dat` → daemon hot-reload & broadcast `token_status_changed`).
- [x] Graceful shutdown (`SIGTERM`/`SIGINT`): tolak pending Gate 4 → kill seluruh active process trees → checkpoint/tutup SQLite WAL → bersihkan `<cache>/spills/`.

---

## 3. Mandatory xUnit Test Matrix (`tests/Haspra.Tests`)
| Kategori | Kasus Uji Wajib |
| :--- | :--- |
| **`AtomicEditEngine`** | Multi-file edit atomik; `CRLF` file cocok dengan `LF` hunk & pertahankan `CRLF`/UTF-8 BOM; multi-hunk bottom-to-top & tolak `OVERLAPPING_HUNKS`; `AMBIGUOUS_HUNK_TARGET` & `HUNK_TARGET_NOT_FOUND`; `FILE_ALREADY_EXISTS`/`FILE_NOT_FOUND`/`DIRECTORY_DELETE_FORBIDDEN`; TOCTOU `CONFLICT_MODIFIED_ON_DISK`; partial-failure multi-file rollback (`ATOMIC_COMMIT_FAILED`); `dryRun: true` tanpa ubah disk. |
| **Guardrails & Process** | `SdlcGuardrailBridge` allow/deny JSON (`exit 0`) & *fail-closed* timeout/crash (`GUARDRAIL_UNAVAILABLE`); blokir `git -c`, `node -e/-r`, `python -c/-m`, `npm exec`, `dotnet fsi/tool`; Windows `npm-cli.js` direct exec; `StandardInput` closed; `MaxConcurrentProcesses = 3`; per-process `WindowsJobObject` / POSIX tree Force-Stop tanpa membunuh proses paralel lain. |
| **Gate 3–4 & Loop Breaker** | Precedence `Pause > Gate 2 > ReadOnly > SessionRule > AlwaysAsk > Safe/Full`; `DELETE` manual di `Safe`, auto di `Full`; multi-file `SessionRule` ALL-match; Loop Breaker trip pada mutasi ke-11 dalam 60s & 3x gagal beruntun; timeout auto-reject (`APPROVAL_TIMEOUT`); client disconnect (`CLIENT_DISCONNECTED`); `APPROVAL_QUEUE_FULL` ke-21. |
| **OAuth 2.1 & Admin API** | `GET /oauth/authorize` PKCE `S256` & `redirect_uri` allowlist; `oauth_authorize` tetap manual saat `Auto-Approve: Full`; `POST /oauth/token` code 60s single-use, Access `24h`, rotating Refresh `30d` + replay revocation; `RotateOAuthSecret` (`grace_10m`/`revoke_now`) & `RevokeOAuthSessions`; Workspace CRUD + `Directory.Exists`; SSE reconnect `snapshot`; CLI `secrets.dat` hot-reload. |

---

## 4. Definition of Done (Exit Gate Fase 2)
- [x] `dotnet build Haspra.slnx` & `dotnet test Haspra.slnx` **100% PASS** untuk seluruh suite Fase 1 + Fase 2.
- [x] Seluruh 8 MCP tools + OAuth 2.1 + 18 Admin API + 10 SSE events lulus integration test in-process (`WebApplicationFactory` / dual-port Kestrel test host).
- [x] Lanjut ke [Fase 3 — Embedded Admin UI, E2E Gemini Web & Cross-OS Packaging](file:///d:/Kevin/www/haspra/docs/phases/phase-3-embedded-ui-and-packaging.md).
