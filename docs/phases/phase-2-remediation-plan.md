# Fase 2 Remediation & Security Hardening Plan (Patch v0.2.1)

- **Target:** Menutup seluruh temuan audit keamanan & reliabilitas (**2 kelompok Critical**, **5 High**, **6 Medium**, dan **minor doc/contract sync**) pada tag `v0.2.0-phase2` (commit `fefd3e6`) agar sistem benar-benar kebal celah sebelum masuk [Fase 3 — Embedded Admin UI, E2E Gemini Web & Cross-OS Packaging](./phase-3-embedded-ui-and-packaging.md).
- **Acuan Kontrak Utama:** [Haspra Specification.md](../Haspra%20Specification.md) (Bagian 1–6), [phase-2-write-guardrails-approval-oauth.md](./phase-2-write-guardrails-approval-oauth.md), dan [AGENTS.md](../../AGENTS.md).
- **Baseline Audit:** Tag `v0.2.0-phase2` @ commit `fefd3e6` (fungsionalitas checklist Fase 2 sudah ~98% terpenuhi, namun masih memiliki celah bypass Gate 2 CLI, celah rate-limit/DoS port `:5100`, bypass Loop Breaker lewat Session Rules, TOCTOU Gate 4→5, kebocoran redaksi di `PendingApprovalDto`, dan beberapa race condition).

---

## Panduan Eksekusi untuk Gemini Web (Wajib Dibaca Sebelum Mulai)

1. **Invariant Mutlak (`AGENTS.md`):**
   - Runtime `.NET 10` (`net10.0`), `Nullable=enable`, `ImplicitUsings=enable`.
   - **DB-First ONLY:** Dilarang keras memakai `dotnet ef migrations` atau Code-First migration. Semua DDL tetap di `src/Haspra.Core/Data/Sql/schema.sql`.
   - **Arah Dependency Zero-Circular:** `Haspra.Core` adalah *leaf project* (nol reference ke `Haspra.Security` maupun `Haspra.Execution`). `Security` & `Execution` hanya mereferensikan `Core`. `Host` adalah composition root.
   - **Zero Exception-as-Control-Flow:** Semua penolakan validasi/bisnis/security gate wajib mengembalikan `Result<T>.Failure(HaspraError)` → di MCP dibungkus `CallToolResult { IsError = true }`.
   - **Dilarang menambahkan `UseHttpsRedirection()`** pada Kestrel dual-port (`:5100`/`:5101`).
   - **Jangan pernah log raw token/secret** (`haspra_live_*`, `haspra_at_*`, `haspra_rt_*`, `haspra_secret_*`, `haspra_code_*`, `haspra_poll_*`). Selalu scrub lewat `IOutputRedactor`.
2. **Urutan Pengerjaan Disarankan:** Kerjakan berurutan **WP-1 → WP-2 → WP-3 → WP-4 → WP-5 → WP-6**. Setelah setiap Work Package selesai, jalankan:
   ```bash
   dotnet build Haspra.slnx
   dotnet test Haspra.slnx
   ```
   agar regresi langsung terdeteksi lebih awal.
3. **Batasan Scope:** Jangan memulai fitur Fase 3 (`wwwroot/index.html`, single-file publish binary). Fokus penuh menuntaskan seluruh hardening patch `v0.2.1` hingga 100% PASS.

---

## WP-1 — Hardening Gate 2 Anti-Bypass (`SdlcGuardrailBridge` & `Gate3PolicyEvaluator`) `[CRITICAL]`

### 1.1 Perbaiki Parser Argumen Anti-Bypass CLI (`python`, `npm`, `dotnet`, `git`, `node`)
- **File:** `src/Haspra.Security/SdlcGuardrailBridge.cs` (`L311-L521`)
- **Akar Masalah:**
  1. **`python` (`L431-L462`):** Baris `if (!arg.StartsWith('-')) break;` berhenti di nilai argumen milik flag ber-parameter seperti `-W ignore` atau `-X utf8`. Akibatnya `python -W ignore -c "import os; ..."` dan `python -X utf8 -m http.server` **lolos Gate 2** (RCE inline).
  2. **`npm` (`L464-L496`):** Mengambil argumen non-flag pertama sebagai `subcommand`. Payload `npm --prefix . exec ...` atau `npm -C . x ...` membaca `"."` sebagai `subcommand`, sehingga **`exec`/`x`/`npx` lolos Gate 2**. Selain itu `npm create` / `npm init` (eksekusi package remote) dan `--userconfig`/`--globalconfig` (baca `.npmrc`) belum diblokir.
  3. **`dotnet` (`L498-L521`):** Pola bug identik — `dotnet --fx-version 10.0.0 tool ...` atau `dotnet --roll-forward LatestMinor fsi ...` membaca nilai flag sebagai `subcommand`, sehingga **`fsi` dan `tool` lolos Gate 2**.
  4. **`git` (`L311-L382`):** `IsForbiddenGitFlag` hanya memblokir `-c` huruf kecil (`Ordinal`), **tidak memblokir `-C` / `-C<path>`** → `git -C/outside/dir show HEAD:file` keluar dari workspace! Selain itu `git diff --output=/path/bebas` dan `git log -p --output=/path/bebas` tidak diblokir → command "read-only" `git` bisa **menulis/menimpa file sembarang di disk**.
  5. **`node` (`L384-L429`):** Belum memblokir `--env-file` / `--env-file-if-exists` (membaca `.env` terlarang ke `process.env`), `--run` (Node 22+ menjalankan script `package.json`), `--test-reporter` / `--test-reporter-destination` (load module JS arbitrer), dan `--inspect*`.
- **Perbaikan Wajib:**
  1. **`ValidatePythonArgs`:**
     - Kenali flag Python yang memakan 1 argumen terpisah: `-W`, `-X`, `--check-hash-based-pycs` (skip nilai argumennya, lanjutkan pemindaian flag).
     - Hanya `break` saat menemukan `--` atau **true script path** (bukan value milik flag sebelumnya).
     - Tetap blokir `-c`, `-m`, bentuk attached (`-c...`, `-m...`), dan combined short flags yang mengandung `c`/`m` (`-uc`, `-Bm`, dll.).
  2. **`ValidateNpmArgs`:**
     - Blokir seluruh flag pengubah direktori/shell/config: `--script-shell`, `--prefix`, `-C`, `--userconfig`, `--globalconfig` (termasuk bentuk `--flag=value` dan attached `-C...`) — user sudah punya parameter `cwd` yang tervalidasi `WorkspacePathGuard`.
     - Kenali global flags npm yang mengambil nilai terpisah (mis. `--workspace`, `-w`, `--cache`, `--registry`, `--loglevel`) saat menentukan posisi `subcommand` sebenarnya.
     - Blokir subcommand: `exec`, `x`, `npx`, `create`, `init`, `explore`, `config` (mencegah mutasi `.npmrc` / eksekusi arbitrer).
  3. **`ValidateDotnetArgs`:**
     - Kenali host flags `dotnet` yang mengambil 1 argumen terpisah (`--fx-version`, `--roll-forward`, `--additionalprobingpath`, `--additional-deps`, `--runtimeconfig`, `--depsfile`, `--arch`, `--os`, `--sdk-version`) agar nilai flag tidak pernah disalahartikan sebagai `subcommand`.
     - Tetap blokir `fsi`, `tool`, serta blokir `exec` (menjalankan `.dll` arbitrer di luar `build`/`test`).
     - Blokir properti MSBuild berbahaya yang dapat menyisipkan target file eksternal: `/p:CustomBefore*`, `-p:CustomBefore*`, `/p:CustomAfter*`, `-p:CustomAfter*`, `/p:Import*`, `--property:CustomBefore*`, `--property:CustomAfter*` (case-insensitive).
  4. **`ValidateGitReadOnlyArgs` & `IsForbiddenGitFlag`:**
     - Blokir `-C` dan `-C<path>` (`arg == "-C"` atau `arg.StartsWith("-C", StringComparison.Ordinal)`), bersama `-c` / `-c<kv>`.
     - Blokir `--output` dan `--output=<path>` (mencegah arbitrary file write pada `git diff` / `git log` / `git show`).
     - Blokir `--textconv`, `--ext-diff`, `--no-index`, `--git-dir`, `--work-tree`, `--exec-path`, `--config-env`, `--upload-pack`, `--receive-pack`, `--super-prefix`, `--namespace`.
     - Untuk `git show` / `git diff` / `git log`, tolak argumen revspec/path yang menargetkan file Hard Secret Denylist (mis. `HEAD:.env`, `:.env`, `appsettings.Secrets.json`, `*.key`, `*.pem`, `.git/...`).
  5. **`ValidateNodeArgs`:**
     - Tambahkan blokir (exact & `=value` prefix, case-insensitive): `--env-file`, `--env-file-if-exists`, `--run`, `--test-reporter`, `--test-reporter-destination`, `--inspect`, `--inspect-brk`, `--inspect-port`, `--inspect-wait`, serta short flag `-C` / `--conditions` bila perlu; pertahankan seluruh blokir existing (`-e`/`--eval`, `-p`/`--print`, `-r`/`--require`, `--import`, `--input-type`, `--loader`, `--experimental-loader`, combined `-pe`/`-er`/`-pr`).

### 1.2 Validasi Path Argumen `run_checks` Terhadap Workspace Root & Perketat `IsSafeRunChecksCommand`
- **File:** `src/Haspra.Security/SdlcGuardrailBridge.cs`, `src/Haspra.Core/Features/Approvals/Gate3PolicyEvaluator.cs` (`L47-L95`)
- **Akar Masalah:**
  - `run_checks` tidak memvalidasi argumen berbentuk path, sehingga `dotnet build C:\outside\evil.csproj`, `node ../outside.js`, `python C:\temp\a.py`, atau `npm run build --prefix /outside` lolos Gate 2 — dan `dotnet build`/`npm run build` bahkan di-**auto-approve** di mode `Auto-Approve (Safe)`.
  - `dotnet format --verify-no-changes` di `Gate3PolicyEvaluator.cs:71` memakai `args.Any(...)` tanpa memeriksa posisi sebelum separator `--`.
- **Perbaikan Wajib:**
  1. Inject `IWorkspacePathGuard` ke `SdlcGuardrailBridge` (tetap *zero circular dependency*, keduanya di `Haspra.Security` / interface di `Haspra.Core`).
  2. Pada `EvaluateAndResolveAsync`, periksa setiap argumen non-flag (dan nilai setelah `=` pada flag file/path) yang terlihat seperti path (mengandung `/`, `\`, `..`, `:`, drive root, UNC, atau cocok nama file/folder):
     - Tolak langsung (`GUARDRAIL_BLOCKED` / `PATH_ESCAPE`) bila mengandung `..`, UNC (`\\`, `//`), atau path absolut yang berada di luar canonical `spec.WorkspaceRootPath`.
     - Bila menunjuk file/path relatif terhadap `spec.WorkingDirectory`, validasi via `pathGuard.ResolveAndValidatePath(spec.WorkspaceRootPath, relFromRoot, allowNonExistentTarget: true)` — sehingga argumen yang mengarah ke `.env` / `secrets.dat` / `.git` atau symlink ke luar workspace ditolak di Gate 2!
     - *(Pastikan argumen non-path biasa seperti `--filter "FullyQualifiedName~Foo"`, `-v minimal`, `--configuration Release`, `HEAD~1..HEAD` tidak terkena false-positive.)*
  3. Di `Gate3PolicyEvaluator.IsSafeRunChecksCommand`:
     - Untuk `npm run <script>` dan `npm test`: kembalikan `false` (paksa manual Gate 4) jika ada flag `--prefix`, `-C`, `--workspace`, `-w`, atau `--script-shell`.
     - Untuk `dotnet format`: pastikan `--verify-no-changes` muncul **sebelum** argumen `--` (bukan sesudahnya).
     - Untuk `dotnet build` / `dotnet test`: kembalikan `false` bila ada flag `/p:*`, `-p:*`, `--property:*`, atau `-t:*` / `/t:*` (custom MSBuild target/property overrides wajib manual di mode Safe).

### 1.3 Bersihkan Proses Guardrail Saat `CancellationToken` Eksternal Batal
- **File:** `src/Haspra.Security/SdlcGuardrailBridge.cs` (`L602-L622`)
- **Perbaikan Wajib:**
  - Pada `InvokeSdlcGuardrailsScriptAsync`, ubah blok `catch (OperationCanceledException)`:
    - Selalu panggil `TryKillTree(proc)` sebelum return atau rethrow!
    - Jika `ct.IsCancellationRequested`, `throw;` setelah kill; jika timeout internal (`!ct.IsCancellationRequested`), kembalikan `Result.Failure(HaspraErrorCodes.GuardrailUnavailable, 2, ...)`.

---

## WP-2 — Hardening Port Publik `:5100` (OAuth Rate-Limit, DPAPI Lock DoS, `CF-Connecting-IP` & HTTP/1.0 Host) `[CRITICAL]`

### 2.1 Rate-Limit & Audit `AUTH_INVALID` + SSE Broadcast pada Seluruh Permukaan Auth `:5100`
- **File:** `src/Haspra.Host/Endpoints/OAuthEndpoints.cs` (`L75-L202`), `src/Haspra.Host/Authentication/HaspraMcpBearerAuthenticationHandler.cs` (`L109-L134`), `src/Haspra.Host/Authentication/AuthFailureRateLimiter.cs`
- **Akar Masalah:**
  - `POST /oauth/token`, `POST /oauth/revoke`, dan `GET /oauth/authorize/{reqId}/status` tidak memakai rate-limiter (hanya `/mcp` dan `GET /oauth/authorize` yang punya).
  - Kegagalan `401 invalid_client` pada `/oauth/token` & `/oauth/revoke` tidak dicatat ke audit trail.
  - `HaspraMcpBearerAuthenticationHandler.RecordAuthFailureAsync` mencatat ke SQLite tetapi **tidak mem-broadcast SSE `audit_entry`** sehingga brute-force tidak tampil real-time di Live Audit Trail.
- **Perbaikan Wajib:**
  1. Inject `AuthFailureRateLimiter`, `IDbContextFactory<HaspraDbContext>`, `IHaspraEventBroadcaster`, dan `IOutputRedactor` (atau bungkus dalam 1 shared helper service `AuthAuditAndRateLimitService` agar DRY!) ke `HaspraMcpBearerAuthenticationHandler` dan `OAuthEndpoints`.
  2. Pada `POST /oauth/token`, `POST /oauth/revoke`, dan `GET /oauth/authorize/{reqId}/status`:
     - Resolusi `clientIp = HaspraMcpBearerAuthenticationHandler.ResolveRealClientIp(context, options.Value)`.
     - Sebelum memproses request, cek `rateLimiter.IsRateLimited(clientIp)` → jika kena limit, langsung kembalikan `429 Too Many Requests` + `Retry-After: 60` + JSON `{ error = "temporarily_unavailable", error_description = "Too many failed authentication attempts. Retry after 60 seconds." }`.
     - Jika hasil `/oauth/token` atau `/oauth/revoke` adalah `401` (`invalid_client`), atau `/oauth/authorize/{reqId}/status` adalah `403` (cookie tidak valid): catat kegagalan di `AuthFailureRateLimiter`, tulis entri `AUTH_INVALID` (Gate 1, `BLOCKED`, ter-redaksi `IOutputRedactor`) ke SQLite `audit_entries`, dan broadcast SSE `audit_entry`.
  3. Pada `HaspraMcpBearerAuthenticationHandler.RecordAuthFailureAsync`:
     - Redaksi `Summary` dan `DetailsJson` via `IOutputRedactor`.
     - Broadcast `AuditEntryDto` ke `IHaspraEventBroadcaster.PublishAsync("audit_entry", dto, CancellationToken.None)` setelah `SaveChangesAsync`.
  4. Di `AuthFailureRateLimiter.EvictStaleBuckets` (`L51-L58`), baca `LastActivityUtc` di dalam `lock (kvp.Value)` agar bebas torn-read lintas thread.

### 2.2 Hilangkan Disk/DPAPI Lock Amplification pada Auth Failure
- **File:** `src/Haspra.Security/BearerTokenAuthService.cs` (`L115-L123`, `L406-L412`, `L802-L808`)
- **Akar Masalah:**
  - Setiap kegagalan `ValidateBearerTokenAsync` atau `ValidateOAuthClientAsync` memanggil `ForceReloadAsync(ct)` yang langsung mengunci `_ioLock`, membaca disk, mendekripsi DPAPI, dan parse JSON. Flood token/secret invalid menyebabkan lock contention & CPU/I/O DoS.
- **Perbaikan Wajib:**
  - Ubah strategi fallback miss menjadi `TryReloadOnMissAsync(ct)`:
    - Cek `File.GetLastWriteTimeUtc(pathProvider.SecretsFilePath)` terlebih dahulu. Jika `lastWrite != _cachedLastWriteUtc`, baru masuk `_ioLock` dan `LoadFromDiskLockedAsync`.
    - Jika `lastWrite == _cachedLastWriteUtc` (mis. filesystem dengan timestamp resolution 1 detik yang jarang berubah dalam 1 detik yang sama), terapkan **cooldown minimum 2 detik** (`_lastMissForceReloadUtc`) di dalam `_cacheSync` sebelum mengizinkan force-reload dari disk. Dengan begitu hot-reload tetap bekerja mulus namun flood 1.000 req/s tidak pernah memicu 1.000x dekripsi DPAPI!

### 2.3 Validasi Ketat `CF-Connecting-IP` & Opsi `TrustCloudflareHeaders`
- **File:** `src/Haspra.Core/Common/HaspraOptions.cs`, `src/Haspra.Host/Authentication/HaspraMcpBearerAuthenticationHandler.cs` (`L136-L150`), `src/Haspra.Host/Endpoints/OAuthEndpoints.cs` (`L19`)
- **Akar Masalah:**
  - `ResolveRealClientIp` mempercayai `CF-Connecting-IP` secara membabi-buta bila peer loopback, tanpa `IPAddress.TryParse` dan tanpa batas panjang. Di belakang **Caddy/Nginx** (didukung Spec §1) yang tidak men-strip `CF-Connecting-IP`, attacker bisa men-spoof header acak setiap request untuk mem-bypass total semua rate-limiter.
- **Perbaikan Wajib:**
  1. Tambahkan properti `public bool TrustCloudflareHeaders { get; set; } = true;` di `HaspraOptions` *(default `true` demi backward-compatibility Cloudflare Tunnel & test eksisting, dengan dokumentasi jelas di `config.json`/spec agar diset `false` saat memakai Caddy/Nginx yang tidak men-strip `CF-Connecting-IP`)*.
  2. Di `ResolveRealClientIp(HttpContext context, bool trustCloudflareHeaders = true)`:
     - Hanya baca `CF-Connecting-IP` jika `trustCloudflareHeaders && isDirectPeerLoopback`.
     - **Wajib validasi ketat:** `val.Length <= 64 && IPAddress.TryParse(val, out var parsedCfIp)` → kembalikan `parsedCfIp.ToString()`. Jika header bukan IP valid (mis. string acak/payload panjang), **abaikan** dan fallback ke `context.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1"`.
  3. Teruskan `options.Value.TrustCloudflareHeaders` dari `HaspraMcpBearerAuthenticationHandler` dan `OAuthEndpoints`.

### 2.4 Tutup Celah Unbounded Memory di Rate-Limiter `/oauth/authorize` & HTTP/1.0 Missing `Host`
- **File:** `src/Haspra.Security/OAuth21Service.cs` (`L529-L559`), `src/Haspra.Host/Middleware/DualPortSecurityMiddleware.cs` (`L54-L62`)
- **Perbaikan Wajib:**
  1. Di `OAuth21Service.IsAuthorizeRateLimited`: tepat setelah loop eviksi bucket stale (`L545`), tambahkan fail-closed cap:
     ```csharp
     if (_authorizeRateBuckets.Count >= MaxRateLimitBuckets)
     {
         return true;
     }
     ```
     agar dictionary tidak pernah tumbuh melampaui `10_000` entri saat IP flood.
  2. Di `DualPortSecurityMiddleware.EnforceMcpPortRulesAsync` (`L54-L62`): tolak juga request dengan `Host` kosong/whitespace bila `opts.AllowedHosts.Count > 0`:
     ```csharp
     if (opts.AllowedHosts.Count > 0 &&
         (string.IsNullOrWhiteSpace(reqHost) ||
          !opts.AllowedHosts.Any(h => string.Equals(h, reqHost, StringComparison.OrdinalIgnoreCase))))
     ```

---

## WP-3 — Hardening Gate 3–5 (`LoopBreaker`, `SessionRuleStore`, TOCTOU Gate 4→5, Pause & Workspace Lifecycle) `[HIGH]`

### 3.1 Tutup Bypass `LoopBreaker` Lewat `SessionRuleStore`
- **File:** `src/Haspra.Core/Common/Contracts.cs`, `src/Haspra.Core/Features/Approvals/LoopBreaker.cs` (`L55-L161`), `src/Haspra.Core/Features/McpTools/ApplyEditsSlice.cs` (`L178-L215`), `src/Haspra.Core/Features/McpTools/RunChecksSlice.cs` (`L132-L176`)
- **Akar Masalah:**
  - `LoopBreaker` hanya trip jika `AutoApproveMode != "off"`, dan hanya menurunkan `AutoApproveMode` ke `"off"`. AI yang memiliki `SessionRule` aktif tetap lolos fast-path (`SESSION`) tanpa pernah dihentikan Loop Breaker, bahkan saat `AutoApproveMode == "off"`.
- **Perbaikan Wajib:**
  1. Ubah `RecordMutationAttemptAsync` dan `RecordActionOutcomeAsync` agar menerima flag `bool hasActiveFastPath` (atau cek `autoApproveActive || sessionRuleStore.GetRules().Count > 0`):
     - `LoopBreaker` tetap trip ketika `count > maxPerMinute` atau `nextCount >= maxFailures` selama ada fast-path aktif (**baik `AutoApproveMode != "off"` maupun `SessionRule` aktif**).
     - Saat trip: turunkan `AutoApproveMode` ke `"off"`, set `_triggered = true`, emit SSE `mode_changed` + audit `LOOP_BREAKER_TRIPPED`.
  2. Di `ApplyEditsHandler` dan `RunChecksHandler`:
     - Evaluasi `var lbCheck = await loopBreaker.RecordMutationAttemptAsync(...)` terlebih dahulu.
     - **Jika `loopBreaker.GetStatus().Triggered` bernilai `true`**, **lewati `sessionRuleStore.TryMatch*`** (jangan izinkan fast-path `SESSION`!) sehingga seluruh mutasi/eksekusi **wajib masuk Gate 4 manual** sampai owner menekan `Dismiss` atau mengganti mode!
     - *(Tetap pastikan precedence normal: bila `LoopBreaker` tidak triggered, urutan tetap `Pause > Gate 2 > ReadOnly > SessionRule > AlwaysAsk > Safe/Full`.)*

### 3.2 Re-Verify Gate 1–2 Tepat Sebelum Gate 5 Commit / Execution + Pause Behavior
- **File:** `src/Haspra.Core/Features/McpTools/ApplyEditsSlice.cs` (`L248-L254`), `src/Haspra.Core/Features/McpTools/RunChecksSlice.cs` (`L227-L240`), `src/Haspra.Core/Features/Security/SetPausedSlice.cs`, `src/Haspra.Security/OAuth21Service.cs` (`L45-L64`)
- **Akar Masalah:**
  - Selama menunggu di Gate 4 (maks 75s), owner bisa mengaktifkan `Pause All Calls`, menonaktifkan/mengubah workspace jadi `ReadOnly`, atau berpindah ke protected branch (`main`), tetapi Gate 5 tetap jalan tanpa re-check.
- **Perbaikan Wajib:**
  1. Di `ApplyEditsHandler`, tepat sebelum `atomicEditEngine.CommitAsync(...)`:
     - Cek `if (controlState.IsPaused)` → return `Failure(HaspraErrorCodes.HaspraPaused, gate: 1, ...)`.
     - Query ulang `workspace` dari `dbContextFactory` → jika null (`WORKSPACE_NOT_FOUND`), `!Enabled` (`WORKSPACE_DISABLED`), `Policy == "ReadOnly"` (`WORKSPACE_READONLY`), atau `RootPath` berubah (`CONFLICT_MODIFIED_ON_DISK`, retryable: true) → batalkan aman!
     - Cek ulang `gitContextService.GetBranchInfoAsync(freshWorkspace.RootPath, freshWorkspace.GetProtectedBranches(), ct)` → jika `IsOnProtectedBranch` → return `Failure(HaspraErrorCodes.ProtectedBranch, gate: 2, ...)`.
  2. Di `RunChecksHandler`, tepat sebelum `processRunner.ExecuteAsync(...)`:
     - Cek `if (controlState.IsPaused)` → return `Failure(HaspraErrorCodes.HaspraPaused, gate: 1, ...)`.
     - Query ulang `workspace` dari `dbContextFactory` → jika null (`WORKSPACE_NOT_FOUND`), `!Enabled` (`WORKSPACE_DISABLED`), atau `RootPath` berubah (`PATH_ESCAPE` / `CONFLICT_MODIFIED_ON_DISK`) → batalkan aman!
  3. Di `SetPausedHandler`: ketika `request.Paused == true`, panggil `await approvalGateService.RejectAllPendingAsync("Haspra paused by user.", ct)` agar panic button langsung mengosongkan antrean pending secara deterministik.
  4. Di `OAuth21Service.StartAuthorizeAsync`: inject `ISystemControlState` dan tolak permintaan baru saat `controlState.IsPaused == true` dengan HTTP `503` `{ error = "temporarily_unavailable", error_description = "Haspra is paused by user." }`.

### 3.3 Larang Scope `cmd:<exe>` Tanpa Subcommand & Bersihkan Stale Session Rules + Cache `.gitignore`
- **File:** `src/Haspra.Core/Features/Approvals/Gate3PolicyEvaluator.cs` (`L144-L157`), `src/Haspra.Core/Features/Approvals/SessionRuleStore.cs` (`L224-L229`), `src/Haspra.Core/Common/Contracts.cs`, `src/Haspra.Core/Features/Workspaces/WorkspaceCrudSlices.cs`, `src/Haspra.Core/Features/McpTools/ApplyEditsSlice.cs`
- **Perbaikan Wajib:**
  1. **Larang `cmd:<exe>` terlalu luas:**
     - Di `Gate3PolicyEvaluator.BuildRunChecksScopeOptions`: hapus branch fallback `scope = $"cmd:{exe}"`. Jika perintah selain `verify_gate` tidak memiliki argumen subcommand/script non-flag di `args[0]` (mis. `node --version`, `python --version`), kembalikan `[]` (*Approve Once only*, tidak boleh dibuat Session Rule).
     - Untuk `node <script>` / `python <script>`, pastikan hanya men-generate scope jika `args[0]` tidak diawali `-` (mis. `cmd:node scripts/check.mjs`).
     - Di `SessionRuleStore.IsValidPattern("run_checks", pattern)`: hanya izinkan `cmd:verify_gate` (1 token) **atau** minimal 2 token (`cmd:<exe> <subcommand> [...]`) dengan token kedua **tidak** diawali `-`.
  2. **Hapus stale `SessionRule` saat Workspace dihapus / diubah:**
     - Tambahkan `Task<int> RemoveRulesForWorkspaceAsync(string workspace, CancellationToken ct = default)` pada `ISessionRuleStore` & `SessionRuleStore` (jika ada yang terhapus, broadcast `session_rules_updated`).
     - Panggil di `DeleteWorkspaceHandler`, dan di `UpdateWorkspaceHandler` setiap kali `RootPath` berubah, `Enabled` menjadi `false`, atau `Policy` berubah ke `"ReadOnly"`.
  3. **Invalidasi cache `.gitignore` pasca `apply_edits`:**
     - Inject `IGitIgnoreMatcher` ke `ApplyEditsHandler`. Setelah `CommitAsync` sukses, jika ada file di `commitRes.Value.Files` dengan `Path.GetFileName(f.Path).Equals(".gitignore", StringComparison.OrdinalIgnoreCase)`, panggil `gitIgnoreMatcher.InvalidateCache(workspace.RootPath)`.

---

## WP-4 — Redaksi Secret Menyeluruh, Eksklusi Secret di Git Diff, Revokasi Auth Code & Windows 8.3 Guard `[HIGH]`

### 4.1 Redaksi `DiffLines` / `DeletePreviewLines` & Lengkapi Pola `OutputRedactor`
- **File:** `src/Haspra.Execution/AtomicEditEngine.cs` (`L10-L13`, `L118-L137`), `src/Haspra.Security/OutputRedactor.cs` (`L10`)
- **Perbaikan Wajib:**
  1. Inject `IOutputRedactor` ke `AtomicEditEngine` (dari `Haspra.Core.Common`).
  2. Sebelum membentuk `PreparedEditFileDto` (yang masuk ke `PendingApprovalDto`, SSE `pending_approval`, dan `GET /admin/api/state`), jalankan `outputRedactor.Redact(...)` pada setiap `EditDiffLineDto.Text` di `DiffLines` dan setiap string di `DeletePreviewLines` *(jangan mengubah `NewContentBytes` yang akan ditulis ke disk — hanya payload preview/diff DTO!)*.
  3. Di `OutputRedactor.cs` (`L10`), perluas regex token menjadi:
     ```csharp
     @"haspra_(?:live|at|rt|secret|code|poll)_[A-Za-z0-9_\-]+"
     ```

### 4.2 Eksklusi Hard Secret Denylist pada `git_status_diff`
- **File:** `src/Haspra.Execution/GitContextService.cs` (`L25-L57`)
- **Perbaikan Wajib:**
  - Inject `IWorkspacePathGuard` ke `GitContextService`.
  - Untuk mode `diff_unstaged`, `diff_staged`, `diff_stat` saat `relativePath` kosong atau menunjuk direktori (bukan 1 file spesifik yang sudah lolos `WorkspacePathGuard`):
    - Tambahkan separator `--` (bila belum ada), path target (atau `.`), diikuti pathspec exclude untuk setiap pola `HardSecretDenylistPatterns` (kecuali `.git` yang sudah diabaikan git), memakai sintaks git standar `:(exclude,icase)<pattern>` dan `:(exclude,icase)**/<pattern>` (mis. `:(exclude,icase).env*`, `:(exclude,icase)**/.env*`, `:(exclude,icase)*.key`, `:(exclude,icase)**/*.key`, `:(exclude,icase)appsettings.Secrets.json`, `:(exclude,icase)credentials.json`, dll.).
    - Untuk mode `status`, saring baris output `git status -s` menggunakan `pathGuard.IsSecretPath(...)` agar nama/status file rahasia (seperti `.env` untracked) juga tidak dibocorkan ke AI.

### 4.3 Batalkan Pending Authorization Codes Saat `RevokeAllOAuthSessions`
- **File:** `src/Haspra.Core/Common/Contracts.cs`, `src/Haspra.Security/OAuth21Service.cs`, `src/Haspra.Core/Features/Security/SecurityTokenSlices.cs` (`L69-L92`)
- **Perbaikan Wajib:**
  - Tambahkan method `int ClearPendingAuthorizationCodes()` pada `IOAuth21Service` / `OAuth21Service` yang mengosongkan `_authorizationCodes` (dan menandai pending state yang sudah approved tapi belum ditukar sebagai revoked bila perlu).
  - Inject `IOAuth21Service` ke `RevokeOAuthSessionsHandler` dan panggil `oauth21Service.ClearPendingAuthorizationCodes()` tepat setelah `authService.RevokeAllOAuthSessionsAsync(ct)`.

### 4.4 Pertahanan Windows 8.3 Short Filename pada `WorkspacePathGuard`
- **File:** `src/Haspra.Security/WorkspacePathGuard.cs` (`L88-L100`, `L166-L173`)
- **Perbaikan Wajib:**
  - Di Windows (`OperatingSystem.IsWindows()`), setelah `canonicalTarget` diperoleh (untuk file/direktori yang sudah ada di disk), ekspansi 8.3 short path ke long path menggunakan P/Invoke `kernel32.dll!GetLongPathNameW` (fallback aman ke `canonicalTarget` bila path belum eksis) **sebelum** menghitung `finalRel` dan mengecek `IsSecretPath(finalRel)`.
  - Dengan begitu request seperti `APPSET~1.JSO` atau `CREDEN~1.JSO` di volume NTFS dengan 8.3 aktif langsung terdeteksi sebagai `appsettings.Secrets.json` / `credentials.json` → `SECRET_DENIED`.

---

## WP-5 — Reliability, Concurrency & Doc/Contract Sync `[MEDIUM]`

### 5.1 Tutup Lost-Update Race `secrets.dat` Antara CLI dan Daemon
- **File:** `src/Haspra.Security/BearerTokenAuthService.cs` (`L268-L636`)
- **Perbaikan Wajib:**
  - Buat helper internal `private async Task EnsureLatestLoadedLockedAsync(CancellationToken ct)` yang dipanggil di dalam `_ioLock`:
    - Jika `File.Exists(pathProvider.SecretsFilePath)` dan (`_cached is null` ATAU `File.GetLastWriteTimeUtc(pathProvider.SecretsFilePath) != _cachedLastWriteUtc`), panggil `await LoadFromDiskLockedAsync(ct)`.
  - Panggil `EnsureLatestLoadedLockedAsync(ct)` menggantikan `if (_cached is null) await LoadFromDiskLockedAsync(ct)` di seluruh mutator: `RevokePreviousStaticTokenAsync`, `RotateOAuthClientSecretAsync`, `RevokePreviousOAuthClientSecretAsync`, `RevokeAllOAuthSessionsAsync`, `IssueOAuthSessionAsync`, `RefreshOAuthSessionAsync`, dan `RevokeOAuthTokenAsync`.

### 5.2 Jalankan Journaled Rollback Saat `OperationCanceledException` di `AtomicEditEngine`
- **File:** `src/Haspra.Execution/AtomicEditEngine.cs` (`L299-L314`)
- **Perbaikan Wajib:**
  - Tambahkan blok `catch (OperationCanceledException)` sebelum/bersama `catch (Exception ex)`:
    ```csharp
    catch (OperationCanceledException)
    {
        if (committed.Count > 0)
        {
            logger.LogWarning("Atomic commit cancelled on '{FilePath}'. Executing journaled rollback for {Count} committed file(s).",
                activeFilePath, committed.Count);
            await RollbackCommittedAsync(committed).ConfigureAwait(false);
        }
        throw;
    }
    ```
  - Pastikan `RollbackCommittedAsync` selalu memakai `CancellationToken.None` (sudah benar di `L1061`) dan `CleanupTempFiles(staged)` tetap jalan di `finally`.

### 5.3 Anti-OOM Bounded Chunk Reader di `ControlledProcessRunner.DrainStreamAsync`
- **File:** `src/Haspra.Execution/ControlledProcessRunner.cs` (`L305-L332`)
- **Akar Masalah:** `reader.ReadLineAsync()` mem-buffer 1 baris tanpa `\n` sampai ratusan MB di RAM sebelum `SharedCaptureBudget` diperiksa.
- **Perbaikan Wajib:**
  - Ganti `reader.ReadLineAsync()` dengan loop `reader.ReadAsync(charBuffer, 0, charBuffer.Length)` memakai buffer tetap `char[4096]`.
  - Hitung UTF-8 byte tiap chunk terhadap `SharedCaptureBudget` (`2 MiB`) secara langsung sebelum append ke `StringBuilder`, dan pecah tail SSE pada `\n` dengan cap panjang 1 baris tail (mis. maks `2048` karakter per baris tail + suffix `…[truncated]`) sehingga 1 baris raksasa tanpa newline tetap ter-cap di 2 MiB tanpa pernah memicu OOM!

### 5.4 Amankan Win32 Handle di `WindowsJobObjectProcessGuard` dengan `SafeHandle`
- **File:** `src/Haspra.Execution/ProcessGuards.cs` (`L28-L125`)
- **Perbaikan Wajib:**
  - Bungkus `_jobHandle` menggunakan `SafeHandleZeroOrMinusOneIsInvalid` (mis. `private sealed class SafeJobObjectHandle : SafeHandleZeroOrMinusOneIsInvalid`) dan lindungi akses `Attach`/`TerminateTree`/`Dispose` dengan `lock (_handleSync)` + pengecekan `IsInvalid || IsClosed` agar `KillProcessAsync` konkuren tidak pernah memanggil `TerminateJobObject` pada handle yang sudah ditutup/direcycle OS.

### 5.5 Graceful Shutdown Ordering & Minor Contract/Doc Sync
- **File:** `src/Haspra.Host/Program.cs`, `src/Haspra.Host/Services/SpillPurgeHostedService.cs`, `src/Haspra.Host/Endpoints/DiscoveryAndHealthEndpoints.cs`, `docs/Haspra Specification.md`
- **Perbaikan Wajib:**
  1. **Graceful Shutdown 2-Tahap (`SpillPurgeHostedService.cs`):** Inject `IHostApplicationLifetime`.
     - Pada `StopAsync` (saat server mulai berhenti): (1) tolak seluruh pending Gate 4 approvals, (2) bunuh seluruh active process trees.
     - Daftarkan callback pada `lifetime.ApplicationStopped` (tepat setelah Kestrel selesai menutup listener & mengeringkan request aktif) — dengan fallback idempotent di `StopAsync` jika `StopAsync` dipanggil langsung dalam unit test! — untuk: (3) `PRAGMA wal_checkpoint(TRUNCATE)` + `SqliteConnection.ClearAllPools()`, dan (4) `spillCacheStore.PurgeAll()`.
  2. **Sinkronisasi Minor:**
     - Update [DiscoveryAndHealthEndpoints.cs](file:///d:/Kevin/www/haspra/src/Haspra.Host/Endpoints/DiscoveryAndHealthEndpoints.cs#L49): ubah `phase = 1` menjadi `phase = 2`.
     - Update [docs/Haspra Specification.md](file:///d:/Kevin/www/haspra/docs/Haspra%20Specification.md#L800): ubah status **Fase 2** dari `Next` menjadi **`Selesai — Verified`** (dan **Fase 3** menjadi `Next`).
     - Pada [docs/Haspra Specification.md](file:///d:/Kevin/www/haspra/docs/Haspra%20Specification.md#L352), tambahkan catatan singkat pada baris `PROCESS_KILLED` bahwa `run_checks` mengembalikan hasil terstruktur `RunChecksOutput { killedByUser: true | timedOut: true }` (atau jika gagal di luar runner mengembalikan `PROCESS_KILLED`) agar tidak ada ambigu dengan kontrak `RunChecksOutput`.

---

## WP-6 — Mandatory xUnit Regression Test Matrix & Exit Gate `v0.2.1`

Tambahkan kasus uji regresi berikut ke `tests/Haspra.Tests/` agar **seluruh celah WP-1 s/d WP-5 terkunci permanen**:

| File Test | Kasus Uji Regresi Wajib |
| :--- | :--- |
| **`GuardrailAndProcessRunnerTests.cs`** | 1. **Gate 2 Anti-Bypass Lanjutan:** `python -W ignore -c "print(1)"`, `python -X utf8 -m http.server`, `npm --prefix . exec evil`, `npm -C . x evil`, `npm create evil`, `npm init evil`, `npm --userconfig=.npmrc test`, `dotnet --fx-version 10.0.0 tool list`, `dotnet --roll-forward LatestMinor fsi`, `dotnet exec evil.dll`, `dotnet build /p:CustomBeforeMicrosoftCommonTargets=evil.targets`, `git -C../other status`, `git -C/tmp show HEAD:x`, `git diff --output=pwned.txt`, `git log -p --output=pwned.txt`, `node --env-file=.env app.js`, `node --run build`, `node --test-reporter=evil.js`. Semua wajib gagal dengan `GUARDRAIL_BLOCKED`.<br>2. **Path Escape pada Argumen `run_checks`:** `node ../outside.js`, `dotnet build C:\Windows\evil.csproj`, `node .env` → diblokir Gate 2.<br>3. **`IsSafeRunChecksCommand` Tightening:** `npm run build --prefix ../x`, `dotnet build /p:Foo=Bar`, `dotnet format -- --verify-no-changes` → `false` (tidak auto-approve di mode Safe).<br>4. **OOM Guard Stdout Tanpa Newline:** Jalankan proses yang mencetak > 3 MiB karakter `'A'` tanpa `\n` → output ter-cap pada `MaxCapturedOutputBytes` (2 MiB), `Truncated == true`, tanpa OOM.<br>5. **Guardrail Cancel Kill:** Cancel `CancellationToken` saat `sdlc-guardrails.mjs` sleep → proses `node` langsung mati (tidak leak). |
| **`OAuth21AndTokenRotationTests.cs`** | 1. **Rate-Limit + Audit + SSE pada `/oauth/token` & `/oauth/revoke`:** 10x `client_secret` salah dari IP sama → request ke-11 kembalikan `429` + `Retry-After: 60`, tercatat di `audit_entries` (`AUTH_INVALID`), dan SSE `audit_entry` terpancar.<br>2. **Revoke Sessions Membatalkan Pending Auth Code:** Approve `/oauth/authorize` → dapat `code` → panggil `POST /admin/api/security/oauth/revoke-sessions` → tukar `code` di `POST /oauth/token` wajib gagal `400 invalid_grant`.<br>3. **OAuth Blocked When Paused:** Set `Pause = true` → `GET /oauth/authorize` ditolak `503`.<br>4. **Unbounded Bucket Cap:** Simulasikan bucket penuh di `OAuth21Service` → IP baru langsung `429` tanpa menambah ukuran dictionary.<br>5. **`secrets.dat` CLI vs Daemon Lost-Update Regression:** CLI `haspra token rotate` mengubah PAT di disk → sebelum watcher debounce, daemon menjalankan `IssueOAuthSessionAsync` / `RotateOAuthClientSecretAsync` → PAT baru dari CLI **tetap valid** (tidak tertimpa cache lama). |
| **`DualPortAndAuthTests.cs` & `AuthAndCliTests.cs`** | 1. **`CF-Connecting-IP` Spoofing & Validation:** Header `CF-Connecting-IP: not-an-ip-injection` diabaikan (fallback ke `RemoteIpAddress`); saat `TrustCloudflareHeaders = false`, `CF-Connecting-IP: 1.2.3.4` diabaikan walau peer loopback.<br>2. **SSE Broadcast pada `AUTH_INVALID` `/mcp`:** Token Bearer salah pada `POST /mcp` memancarkan event SSE `audit_entry` secara real-time.<br>3. **DPAPI Reload Cooldown:** 10x invalid token berturut-turut dalam < 1 detik tanpa perubahan `secrets.dat` tidak men-trigger disk decrypt berulang.<br>4. **Empty `Host` Header pada `:5100`:** Request tanpa `Host` saat `AllowedHosts` terisi ditolak `400`. |
| **`Gate3And4ApprovalLoopBreakerTests.cs`** | 1. **Loop Breaker Memutus `SessionRuleStore`:** Aktifkan rule `workspace:*` (bahkan dengan `AutoApproveMode = "off"`) → lakukan 11 mutasi dalam 60s atau 3x gagal beruntun → Loop Breaker trip (`LOOP_BREAKER_TRIPPED`), panggilan berikutnya **wajib masuk Gate 4 manual** (tidak lolos `SESSION`) sampai `Dismiss`.<br>2. **TOCTOU Gate 4 → Gate 5:** Antrekan `apply_edits` di Gate 4 → sebelum approve, ubah workspace ke `ReadOnly` / `Enabled=false` / checkout ke protected branch / aktifkan `Pause` → begitu di-resolve, commit wajib dibatalkan aman dengan error code sesuai (`WORKSPACE_READONLY` / `WORKSPACE_DISABLED` / `PROTECTED_BRANCH` / `HASPRA_PAUSED`).<br>3. **Pause Clears Pending Queue:** Aktifkan `Pause = true` saat ada pending approval → pending approval langsung ditolak bersih.<br>4. **No Bare `cmd:node`/`cmd:python` Scope:** `BuildRunChecksScopeOptions` untuk `node --version` mengembalikan `[]`, dan `SessionRuleStore.IsValidPattern("run_checks", "cmd:node")` mengembalikan `false`.<br>5. **Stale Session Rules Cleared on Workspace Delete/RootPath Change:** Buat rule `workspace:*` pada `ws1`, ubah `RootPath` `ws1` (atau delete + recreate `ws1`) → rule sesi lama otomatis hilang. |
| **`AtomicEditEngineTests.cs` & `PathAndSecretGuardTests.cs` & `ReadOnlyToolsAndSpillTests.cs`** | 1. **Redaksi `PendingApprovalDto`:** Edit file non-denylist yang memuat `haspra_live_secret123` / `Authorization: Bearer abc` / `haspra_code_xyz` → `DiffLines` & `DeletePreviewLines` ter-redaksi `[REDACTED]` (serta `GET /admin/api/state` tidak membocorkan secret), namun konten file yang ditulis ke disk tetap utuh.<br>2. **Rollback on Cancellation:** Cancel `CancellationToken` di `BeforeCommitFileHook` file ke-2 → file ke-1 otomatis di-rollback ke isi awal.<br>3. **`.gitignore` Cache Invalidation:** Edit `.gitignore` lewat `apply_edits` → `batch_search` langsung menghormati aturan `.gitignore` baru.<br>4. **`git_status_diff` Secret Exclusion:** Stage/ubah `.env` dalam repo test → `git_status_diff` (`status`, `diff_staged`, `diff_unstaged`) tidak membocorkan isi maupun entri `.env`.<br>5. **Windows 8.3 Short Name Guard (Windows only):** Bila volume mendukung 8.3 short name untuk `appsettings.Secrets.json`, `ResolveAndValidatePath` dengan short name tetap mengembalikan `SECRET_DENIED`. |

---

### Definition of Done (Exit Gate Patch `v0.2.1`)
- [ ] `dotnet build Haspra.slnx --configuration Release` → **0 Error(s), 0 Warning(s)** kritis.
- [ ] `dotnet test Haspra.slnx --configuration Release --verbosity normal` → **100% PASS** (seluruh suite Fase 1 + Fase 2 + seluruh test regresi WP-6).
- [ ] Seluruh invariant `AGENTS.md` tetap terjaga (zero `Migrations/`, zero circular `<ProjectReference>`, zero `UseHttpsRedirection()`, `AGENTS.md <= 4 KB`).
- [ ] Status Fase 2 di `docs/Haspra Specification.md` tersinkronisasi (`Selesai — Verified`), siap buat tag `v0.2.1-hardened` dan lanjut ke **Fase 3**.
