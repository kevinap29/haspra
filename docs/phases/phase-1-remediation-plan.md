# Fase 1 Remediation & Hardening Plan (Zero-Bug Exit Gate)

- **Target:** Membuat [Fase 1 — Foundation, Security & 6 Read-Only MCP Tools](./phase-1-foundation-security-readonly.md) lulus **100% Green** tanpa bug dari level **Critical** hingga **Minor**, serta menutup 100% celah pada Mandatory xUnit Test Matrix sebelum masuk Fase 2.
- **Acuan Kontrak Utama:** [Haspra Specification.md](../Haspra%20Specification.md) (Bagian 1–5) & [AGENTS.md](../../AGENTS.md).
- **Baseline Audit:** Commit `d403156` (39/39 xUnit test existing lulus, namun masih ditemukan **3 temuan Critical**, **10 temuan Medium/Minor**, dan **12 celah test matrix**).

---

## Panduan Eksekusi untuk Gemini Web (Wajib Dibaca Sebelum Mulai)

1. **Invariant Mutlak (`AGENTS.md`):**
   - Runtime `.NET 10` (`net10.0`), `Nullable=enable`, `ImplicitUsings=enable`.
   - **DB-First ONLY:** Dilarang keras memakai `dotnet ef migrations` atau Code-First migration. Semua DDL tetap di `src/Haspra.Core/Data/Sql/schema.sql`.
   - **Arah Dependency Zero-Circular:** `Haspra.Core` adalah *leaf project* (nol reference ke `Security`/`Execution`). `Security` & `Execution` hanya reference `Core`. `Host` adalah composition root.
   - **Zero Exception-as-Control-Flow:** Semua penolakan bisnis/validasi/security gate wajib mengembalikan `Result<T>.Failure(HaspraError)` → di MCP dibungkus `CallToolResult { IsError = true }`.
   - **Dilarang menambahkan `UseHttpsRedirection()`** pada Kestrel dual-port (`:5100`/`:5101`).
   - **Jangan log raw secret/token** (`haspra_live_*`, `haspra_at_*`, `haspra_rt_*`, `haspra_secret_*`).
2. **Urutan Pengerjaan Disarankan:** Kerjakan berurutan **WP-1 → WP-2 → WP-3 → WP-4 → WP-5 → WP-6 → WP-7**. Setelah setiap Work Package selesai, jalankan `dotnet build Haspra.slnx` dan `dotnet test Haspra.slnx` agar regresi langsung terdeteksi.
3. **Batasan Scope:** Jangan mengimplementasikan fitur Fase 2 (`apply_edits`, `run_checks`, `ApprovalGateService`, `OAuth21Service`, SSE hub, 18 Admin endpoints). Fokus penuh menuntaskan dan mengeraskan Fase 1 hingga 100% bersih.

---

## WP-1 — Critical Security Hardening (Gate 2) `[CRITICAL]`

### 1.1 Perbaiki Intermediate Symlink/Junction Escape di `WorkspacePathGuard`
- **File:** `src/Haspra.Security/WorkspacePathGuard.cs` (`L213-L254`)
- **Akar Masalah:**
  `ResolveCanonicalTargetWithAncestorWalk` berhenti berjalan naik begitu `File.Exists(current)` atau `Directory.Exists(current)` bernilai `true`, lalu hanya memanggil `ResolveLinkTarget(returnFinalTarget: true)` pada segmen *leaf*. Di .NET, `FileSystemInfo.ResolveLinkTarget` **tidak** me-resolve symlink/junction pada direktori parent di tengah path. Akibatnya, path seperti `workspace/link_out/secret.txt` atau `workspace/link_out/existing_sub/newfile.txt` (di mana `link_dir` adalah symlink/junction ke luar workspace) lolos dari Gate 2.
- **Perbaikan Wajib:**
  1. Ganti resolusi path dengan **walk segmen demi segmen (top-down)** dari root ke leaf (atau canonicalize setiap segmen direktori eksisting satu per satu):
     - Pecah `Path.GetFullPath(fullPath)` menjadi root + segmen.
     - Untuk setiap segmen yang ada di disk (file, direktori, atau dangling symlink dengan `LinkTarget != null`), panggil `ResolveLinkTarget(returnFinalTarget: true)` dan terapkan `CanonicalizeMacOsSystemPrefix(...)`.
     - Jika target link ditemukan, lanjutkan path dari target canonical tersebut lalu evaluasi sisa segmen di belakangnya (batasi kedalaman resolusi mis. maks 32 hop untuk mencegah loop symlink tak terbatas → kembalikan `null` / `PATH_ESCAPE`).
     - Untuk target belum ada (`allowNonExistentTarget: true`), pastikan seluruh segmen leluhur yang ada sudah di-resolve penuh terlebih dahulu baru tempelkan segmen ekor yang belum eksis.
     - Jika `allowNonExistentTarget == false` dan terdapat dangling symlink, kembalikan `PATH_ESCAPE`.
  2. Perbaiki `CanonicalizeMacOsSystemPrefix` (`L128-L136`):
     - Gunakan `StringComparison.OrdinalIgnoreCase` (karena APFS macOS default case-insensitive untuk `/Var`, `/TMP`).
     - Sediakan helper internal/testable `CanonicalizeMacOsSystemPrefix(string path, bool isMacOs)` agar bisa diuji deterministik pada Windows/Linux CI.

### 1.2 Perbaiki Protected System & Self-Data Directory Check (Bidirectional)
- **File:** `src/Haspra.Security/WorkspacePathGuard.cs` (`L173-L205`)
- **Akar Masalah:**
  `IsProtectedSystemOrSelfDirectory` hanya mengecek `IsSubPathOrEqual(dir, canonicalFullPath)`. Jika user mendaftarkan parent directory seperti `%LOCALAPPDATA%` atau `~` (UserProfile) sebagai workspace, pengecekan itu bernilai `false`, padahal workspace tersebut mencakup `HaspraDataDir` (`haspra.db`, `config.json`) serta `~/.ssh`, `~/.gnupg`, `~/.aws`.
- **Perbaikan Wajib:**
  - Untuk direktori sensitif berbasis user/self (`DataDirectory`, `CacheDirectory`, `~/.ssh`, `~/.gnupg`, `~/.aws`), tolak secara **dua arah**:
    `IsSubPathOrEqual(protectedDir, canonicalFullPath) || IsSubPathOrEqual(canonicalFullPath, protectedDir)`.
  - Untuk direktori OS (`C:\Windows`, `Environment.SpecialFolder.Windows`, `/etc`, `/private/etc`, `/proc`, `/sys`, `/dev`), tetap tolak jika `IsSubPathOrEqual(sysDir, canonicalFullPath)` atau sama persis.

### 1.3 Perbaiki Kebocoran File Rahasia pada Ripgrep (`CodeSearchEngine`)
- **File:** `src/Haspra.Execution/CodeSearchEngine.cs` (`L73-L169`)
- **Akar Masalah:**
  1. `TryRipgrepSearchAsync` (`L87`) hanya mengirim 5 pola exclude `-g` (case-sensitive), sehingga pola lain (`credentials.json`, `appsettings.Secrets.json`, `id_rsa*`, `id_ed25519*`, `.npmrc`, `.pypirc`, `rclone.conf`, `*.pfx`, `*.p12`, `*.jks`, `*.kdbx`) dan variasi huruf besar (`.ENV`) tidak diblokir oleh `rg`.
  2. `IsSecretLineMatch` (`L125`) memakai `rgLine.IndexOf(':')`. Di Windows, karena `searchRoot` dikirim sebagai path absolut (`D:\...\credentials.json:12:...`), `IndexOf(':')` berhenti di huruf drive **`"D"`** → `pathGuard.IsSecretPath("D") == false` → **isi file rahasia bocor keluar lewat `batch_search`**! Selain itu, baris konteks `contextLines` dari `rg` memakai pemisah `-` (bukan `:`) dan `--` sebagai separator grup.
  3. `ExecuteManagedFallbackSearch` (`L133-L169`) mengabaikan `query.ContextLines`.
- **Perbaikan Wajib:**
  1. Saat memanggil `rg`, kirim **relative search path** terhadap `workspaceRoot` (`"."` atau `Path.GetRelativePath(workspaceRoot, searchRoot)`) dengan `WorkingDirectory = workspaceRoot`, sehingga output `rg` selalu berupa path relatif bebas drive letter.
  2. Teruskan **seluruh** pola dari `pathGuard.HardSecretDenylistPatterns` ke `rg` menggunakan flag `--iglob` (case-insensitive!), mis. `!.git/**`, `!**/.git/**`, `!**/.env*`, `!**/*.key`, `!**/*.pem`, `!**/*.pfx`, `!**/*.p12`, `!**/*.jks`, `!**/*.kdbx`, `!**/id_rsa*`, `!**/id_ed25519*`, `!**/.npmrc`, `!**/.pypirc`, `!**/rclone.conf`, `!**/appsettings.Secrets.json`, `!**/secrets.dat`, `!**/credentials.json`.
  3. Perbaiki `IsSecretLineMatch` untuk mengekstrak path secara aman untuk semua mode (`content` dengan regex `^(?<path>.+?)(?::\d+:|-\d+-)`, `count` dengan `^(?<path>.+?):\d+$`, `files_with_matches` raw line, dan abaikan garis pemisah `--` saat mengecek path tapi jangan pernah meloloskan baris konteks milik file rahasia). Strip `workspaceRoot` jika suatu saat path masih absolut.
  4. Implementasikan dukungan `query.ContextLines` (`0..10`) di `ExecuteManagedFallbackSearch` (tampilkan hingga `ContextLines` sebelum & sesudah baris match tanpa duplikasi indeks baris).
  5. Sanitasi environment variables sensitif (`HASPRA_*`, `AWS_*`, `AZURE_*`, `GITHUB_TOKEN`, `OPENAI_*`, `GEMINI_*`, `CLOUDFLARE_*`) pada `ProcessStartInfo.Environment` dan terapkan timeout defensif (mis. `30s`) + kill process saat `CancellationToken` batal.

---

## WP-2 — Migrasi `/mcp` ke Official SDK `ModelContextProtocol.AspNetCore` `[CRITICAL]`

- **File:** `src/Haspra.Host/Haspra.Host.csproj`, `src/Haspra.Host/Program.cs`, `src/Haspra.Host/Mcp/HaspraMcpTools.cs`
- **Akar Masalah:**
  Saat ini `ModelContextProtocol.AspNetCore` tidak terpasang dan diganti handler JSON-RPC 2.0 manual (`McpStreamableHttpEndpoints`), dengan `inputSchema` `tools/list` yang tidak lengkap, tanpa global JSON/exception boundary, dan tidak kompatibel penuh dengan kebutuhan SDK Fase 2 (`IProgress<ProgressNotificationValue>`, Streamable HTTP spec).

### Langkah Implementasi Wajib:
1. **Tambahkan NuGet Package:**
   - Tambahkan `ModelContextProtocol.AspNetCore` versi stabil terbaru yang kompatibel `net10.0` ke `src/Haspra.Host/Haspra.Host.csproj` (jalankan `dotnet add src/Haspra.Host/Haspra.Host.csproj package ModelContextProtocol.AspNetCore` dan pastikan restore + build bersih).
2. **Registrasi di `Program.cs`:**
   ```csharp
   builder.Services
       .AddMcpServer(options =>
       {
           options.ServerInfo = new() { Name = "haspra", Version = "1.0.0" };
       })
       .WithHttpTransport(options =>
       {
           options.SessionMode = HttpServerSessionMode.Stateless;
       })
       .AddAuthorizationFilters()
       .WithTools<HaspraMcpTools>();
   ```
   Dan mapping endpoint:
   ```csharp
   app.MapMcp("/mcp").RequireAuthorization(HaspraMcpBearerAuthenticationOptions.SchemeName);
   ```
   - **Catatan Penting Integrasi Auth:** Pertahankan `HaspraMcpBearerAuthenticationHandler` sebagai default authenticate & challenge scheme agar logika rate-limit **`429 Too Many Requests` + `Retry-After: 60`** dan header RFC 9728 **`401 WWW-Authenticate: Bearer resource_metadata="..."`** tidak terbentur challenge default SDK, serta pertahankan endpoint eksplisit `/.well-known/oauth-protected-resource`, `/.well-known/oauth-protected-resource/mcp`, dan `/.well-known/oauth-authorization-server` di `DiscoveryAndHealthEndpoints.cs`.
3. **Refactor `HaspraMcpTools.cs`:**
   - Hapus `McpCallToolResult`, `McpTextContentBlock`, dan `McpStreamableHttpEndpoints` manual.
   - Beri atribut `[McpServerToolType]` pada class `HaspraMcpTools`.
   - Definisikan ke-6 method tool dengan nama snake_case eksplisit via `[McpServerTool(Name = "...")]` + `[Description("...")]` lengkap pada method, parameter, dan properti DTO argumen agar SDK otomatis men-generate **JSON Schema lengkap** (`items`, `required`, `description`, tipe field) pada `tools/list`:
     1. `[McpServerTool(Name = "list_workspaces")]`
     2. `[McpServerTool(Name = "batch_search")]`
     3. `[McpServerTool(Name = "quick_outline")]`
     4. `[McpServerTool(Name = "read_slices")]`
     5. `[McpServerTool(Name = "git_status_diff")]`
     6. `[McpServerTool(Name = "load_sdlc_context")]`
   - Seluruh method mengembalikan `Task<CallToolResult>` (`ModelContextProtocol.Protocol.CallToolResult`):
     - Sukses: `IsError = false`, `Content = [new TextContentBlock { Text = JsonSerializer.Serialize(result.Value, JsonOptions) }]`.
     - Gagal (`Result<T>.IsFailure`): `IsError = true`, `Content = [new TextContentBlock { Text = JsonSerializer.Serialize(new { errorCode, gate, message, retryable, validationErrors }, JsonOptions) }]`.
     - **Global Exception Boundary di Tool Adapter:** Bungkus setiap pemanggilan `IMediator.SendAsync(...)` dalam `try/catch (Exception ex) when (ex is not OperationCanceledException)` — catat error ter-redaksi via `ILogger` + `IOutputRedactor`, lalu kembalikan `CallToolResult { IsError = true }` dengan `errorCode: "INTERNAL_ERROR", gate: 5, retryable: false` (tanpa pernah membocorkan stack trace!).
4. **Catatan Wajib Protokol Streamable HTTP (`ModelContextProtocol.AspNetCore`):**
   - `StreamableHttpHandler` pada SDK mensyaratkan client mengirim header `Accept: application/json, text/event-stream` pada `POST /mcp` (jika tidak, server menolak dengan `406 Not Acceptable`) dan membalas sebagai SSE stream (`Content-Type: text/event-stream`, `data: {"jsonrpc":"2.0",...}`).
   - Pada mode `HttpServerSessionMode.Stateless`, SDK hanya memetakan `POST /mcp` (tidak memetakan `GET`/`DELETE` stateful).
   - Pastikan test di `DualPortAndAuthTests.cs` mengirimkan header `Accept: application/json, text/event-stream` dan mem-parse JSON-RPC dari payload SSE (`data: ...`) maupun `application/json`.

---

## WP-3 — Mediator Pipeline, Correlation ID & EF Core / SQLite Hygiene `[MEDIUM]`

### 3.1 Korelasi `RequestId` & Transparansi Urutan Pipeline
- **File:** `src/Haspra.Core/Common/Contracts.cs`, `src/Haspra.Core/CoreServiceCollectionExtensions.cs`, `src/Haspra.Core/Mediator/Behaviors/LoggingBehavior.cs`, `src/Haspra.Core/Mediator/Behaviors/AuditBehavior.cs`
- **Perbaikan Wajib:**
  1. Tambahkan scoped context `IHaspraRequestContext` / `HaspraRequestContext` (berisi `string RequestId { get; }` yang dibuat 1x per request/scope) dan inject ke `LoggingBehavior` serta `AuditBehavior`, sehingga `RequestId` di log terstruktur identik dengan `audit_entries.request_id` di SQLite.
  2. Pertahankan urutan registrasi DI yang menjamin penolakan `ValidationBehavior` & `SecurityGateBehavior` selalu teraudit pada fase *post-execution unwind*, dengan komentar eksplisit:
     `LoggingBehavior` (outer) → `AuditBehavior` (catat hasil saat unwind) → `ValidationBehavior` → `SecurityGateBehavior` → `Handler`.
  3. Di `AuditBehavior.cs` (`L73`), saat memanggil `broadcaster.PublishAsync("audit_entry", ...)`, kirim objek DTO terstruktur (sesuai `AuditEntryDto` dengan properti `details` object, bukan `AuditEntryEntity` dengan `DetailsJson` string mentah) agar siap pakai saat SSE aktif di Fase 2.

### 3.2 Perbaiki Kepemilikan Koneksi EF Core & Connection String SQLite WAL
- **File:** `src/Haspra.Core/Data/DbFirstSchemaInitializer.cs` (`L31-L41`), `src/Haspra.Core/CoreServiceCollectionExtensions.cs` (`L26`)
- **Perbaikan Wajib:**
  1. Di `DbFirstSchemaInitializer.cs` (`L31`), **hapus `await using`** pada `var conn = db.Database.GetDbConnection();` (koneksi dimiliki oleh `HaspraDbContext`, jangan di-dispose manual sebelum `db.Database.CloseConnectionAsync()`). Lakukan hal yang sama pada `tests/Haspra.Tests/MediatorAndDatabaseTests.cs` (`L29`).
  2. Di `CoreServiceCollectionExtensions.cs` (`L26`), ubah connection string dari `Cache=Shared` menjadi `Data Source={paths.DatabaseFilePath};Mode=ReadWriteCreate;Pooling=True` (sesuai rekomendasi SQLite untuk WAL mode agar terhindar dari `SQLITE_LOCKED` yang melewati `busy_timeout`).
  3. Di `DbFirstSchemaInitializer.SeedInitialWorkspacesIfEmptyAsync`, validasi setiap `seed.RootPath` menggunakan `IWorkspacePathGuard.ValidateWorkspaceRootPath(...)`; bila tidak valid, lempar error startup yang jelas (fail-fast) dan jangan memasukkan path terlarang ke tabel `workspaces`.

---

## WP-4 — Read-Only Slices, Spill Pagination & Execution Polish `[MEDIUM / MINOR]`

### 4.1 Perbaiki Multi-Line Spill Formatting & UTF-8 Byte Budget di `BatchSearch` & `QuickOutline`
- **File:** `src/Haspra.Core/Features/McpTools/BatchSearchSlice.cs` (`L109-L134`), `src/Haspra.Core/Features/McpTools/QuickOutlineSlice.cs` (`L89-L110`)
- **Perbaikan Wajib:**
  1. Gunakan `JsonSerializerOptions` terpisah dengan `WriteIndented = true` saat menyusun teks yang dikirim ke `spillCacheStore.ApplyBudgetAsync(...)` sehingga file spill memiliki banyak baris (`totalLines > 1`) dan bisa dipaginasi baris demi baris via `read_slices(spillId, startLine, endLine)`.
  2. Saat memangkas `trimmedResults` (`BatchSearch`) dan `trimmed` (`QuickOutline`), hitung ukuran memakai **`Encoding.UTF8.GetByteCount(...)`** dari hasil serialisasi JSON (bukan `.Length` UTF-16) agar payload inline tidak pernah melampaui `MaxInlineBytes` (`8800` byte) walau mengandung emoji/Unicode/escape characters.
  3. Di `QuickOutlineHandler`:
     - Terapkan `outputRedactor.Redact(...)` pada output walau `!budget.Truncated`.
     - Tolak file biner dengan `BINARY_FILE_UNSUPPORTED` (gate 2) sebelum ekstraksi outline (buat helper shared `BinaryFileDetector` di `Haspra.Core` agar DRY dengan `ReadSlicesHandler`).

### 4.2 Cegah Spill-of-a-Spill & Perketat Deteksi Binary/Non-UTF-8 di `ReadSlices`
- **File:** `src/Haspra.Core/Features/McpTools/ReadSlicesSlice.cs`, `src/Haspra.Core/Common/Contracts.cs`, `src/Haspra.Execution/SpillCacheStore.cs`
- **Perbaikan Wajib:**
  1. Tambahkan method `string TruncateInline(string text)` (atau overload pada `ISpillCacheStore`) yang hanya memotong teks secara UTF-8 rune/line-safe sesuai `MaxInlineBytes` **tanpa menulis file spill baru**.
  2. Pada `ReadSlicesHandler` saat membaca `request.SpillId` (`L89-L116`): jika hasil slice dari `ReadSpillSliceAsync` masih melebihi `MaxInlineBytes`, **jangan** panggil `ApplyBudgetAsync` (yang membuat spill baru dari spill lama!). Gunakan `TruncateInline`, kembalikan `Truncated: true`, `SpillId: request.SpillId` (ID spill yang sama!), `TotalLines: slice.TotalLines`, `TotalBytes`, dan `Hint: "Requested range exceeded 8.8 KB UTF-8 budget; request a smaller startLine..endLine range with the same spillId"`.
  3. Pada deteksi file biner (`BinaryFileDetector`): tolak file yang mengandung NUL byte (`0x00`) di 8 KB awal **ATAU** gagal validasi strict UTF-8 (`new UTF8Encoding(false, throwOnInvalidBytes: true)`), serta baca rentang baris dengan `StreamReader` (streaming sampai `endLine` + hitung `totalLines`, dengan batas aman ukuran file / tanpa memuat file raksasa seluruhnya ke array string di RAM).

### 4.3 Perbaikan Minor di `Haspra.Execution` & `Haspra.Security`
- **`src/Haspra.Execution/SpillCacheStore.cs` (`L123`):** Urutkan eviksi FIFO berdasarkan `f.LastWriteTimeUtc` (plus tie-breaker `f.Name`), bukan `f.CreationTimeUtc` (yang tidak konsisten di Linux).
- **`src/Haspra.Execution/OutlineExtractor.cs` (`L120-L139`):** Perbaiki `ExtractJson` agar melacak penutup baik `{`/`}` maupun `[`/`]` (`FindJsonBlockEnd`), sehingga properti JSON bertipe array mengembalikan `[startLine, endLine]` yang akurat.
- **`src/Haspra.Execution/GitContextService.cs` (`L64-L82`):** Tambahkan sanitasi env sensitif (`HASPRA_*`, `AWS_*`, `GITHUB_TOKEN`, dll.) dan timeout defensif (mis. `15s` linked `CancellationTokenSource`) + kill proses bila timeout/cancel.
- **`src/Haspra.Security/NestedGitIgnoreMatcher.cs` (`L151`):** Bandingkan `ScopePrefix` menggunakan `StringComparison.OrdinalIgnoreCase` hanya di Windows/macOS dan `StringComparison.Ordinal` di Linux (konsisten dengan baris 108).

---

## WP-5 — Host Security Hardening, Auth Thread-Safety, Options & CLI `[MEDIUM / MINOR]`

### 5.1 Thread-Safety pada `BearerTokenAuthService`
- **File:** `src/Haspra.Security/BearerTokenAuthService.cs` (`L97-L249`)
- **Perbaikan Wajib:**
  - Lindungi pembacaan & mutasi `_cached` (`OAuthSessions`, `LastUsedUtc`, `LastOAuthUsedUtc`) agar bebas *data race* / `InvalidOperationException: Collection was modified` saat validasi paralel bersamaan dengan reload/penambahan sesi:
    - Bisa memakai `_lock` saat membaca/update atau immutable snapshot (`Volatile.Read` / copy-on-write list) + `Interlocked` untuk timestamp.

### 5.2 Perbaiki Urutan `CF-Connecting-IP` vs `UseForwardedHeaders`
- **File:** `src/Haspra.Host/Program.cs` (`L90-L92`), `src/Haspra.Host/Authentication/HaspraMcpBearerAuthenticationHandler.cs` (`L135-L147`)
- **Akar Masalah:** `app.UseForwardedHeaders()` berjalan sebelum Auth dan langsung menimpa `context.Connection.RemoteIpAddress` dengan `X-Forwarded-For`, sehingga saat masuk `ResolveRealClientIp`, `isFromLoopback` berubah menjadi `false` dan `CF-Connecting-IP` diabaikan.
- **Perbaikan Wajib:**
  - Pasang middleware tipis **sebelum** `app.UseForwardedHeaders()` yang mencatat `context.Items["Haspra.DirectPeerIsLoopback"] = remoteIp is null || IPAddress.IsLoopback(remoteIp);`.
  - Di `ResolveRealClientIp`, cek flag `Haspra.DirectPeerIsLoopback` (fallback ke `remoteIp is null || IPAddress.IsLoopback(remoteIp)`) sehingga `CF-Connecting-IP` dari Cloudflare Tunnel di localhost selalu diprioritaskan meskipun `X-Forwarded-For` juga hadir.

### 5.3 Perbaiki Hardening `:5101`, Constant-Time CSRF & Global HTTP Boundary
- **File:** `src/Haspra.Host/Middleware/DualPortSecurityMiddleware.cs`, `src/Haspra.Host/Program.cs`, `src/Haspra.Host/Endpoints/DiscoveryAndHealthEndpoints.cs`
- **Perbaikan Wajib:**
  1. **Chunked Transfer-Encoding Bypass (`DualPortSecurityMiddleware.cs` `L140-L147`):** Untuk `POST`/`PUT`/`DELETE` di `/admin/api/*`, wajibkan `Content-Type` mengandung `application/json` jika `context.Request.ContentLength is > 0` **ATAU** header `Transfer-Encoding` hadir (`context.Request.Headers.TransferEncoding.Count > 0`).
  2. **Constant-Time CSRF Comparison (`L131-L132`):** Bandingkan `X-Haspra-Csrf` dengan `CryptographicOperations.FixedTimeEquals` (UTF-8 bytes) alih-alih `string.Equals`.
  3. **Global Exception & Payload Limit Boundary:** Tambahkan middleware boundary paling luar di `Program.cs` yang menangkap `BadHttpRequestException` dengan `StatusCode == 413` → kembalikan `413` JSON `{ errorCode: "PAYLOAD_TOO_LARGE", message: "..." }`, dan menangkap unhandled exception lain → kembalikan `500` JSON `{ errorCode: "INTERNAL_ERROR", message: "An unexpected internal error occurred." }` (tanpa stack trace).
  4. **Cross-OS Port Conflict Fail-Fast (`Program.cs` `L102`):** Tangkap `Microsoft.AspNetCore.Connections.AddressInUseException` **dan** `IOException` dengan `InnerException is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }`.
  5. **Thin Host Consistency (`DiscoveryAndHealthEndpoints.cs` `L49-L53`):** Bungkus `POST /admin/api/controls/pause` lewat `IMediator` (`SetPausedCommand` di `Haspra.Core`) agar tidak ada endpoint mutasi yang membypass Mediator, dan rapikan `src/Haspra.Host/Properties/launchSettings.json` (gunakan port `5100`/`5101`, `launchBrowser: false`).

### 5.4 Perbaiki Options Binding, Validator & CLI Subcommands
- **File:** `src/Haspra.Core/Common/HaspraOptions.cs`, `src/Haspra.Host/Program.cs`, `src/Haspra.Host/Cli/CliCommandHandler.cs`
- **Perbaikan Wajib:**
  1. **Format `config.json` Flat (Sesuai Spec Bagian 5):**
     - `haspra init` dan first-run `haspra` (tanpa argumen, saat `config.json` belum ada) menulis flat JSON `HaspraOptions` (tanpa wrapper `{"haspra": ...}`), lalu pada non-Windows set permission file `config.json` menjadi **`0600`**.
     - Samakan prioritas binding di `Program.cs` untuk DI (`AddOptions<HaspraOptions>`) dan `configuredOptions`: bind root configuration dulu, lalu opsional bind section `"Haspra"` (agar backward-compatible dengan file lama bila ada, dan konsisten 100% antara DI & Kestrel startup).
  2. **Lengkapi `HaspraOptionsValidator`:**
     - Tambahkan validasi untuk: `AllowedAdminHosts` tidak boleh kosong, `OAuth.AuthorizeTimeoutSeconds` (`10..600`), `OAuth.MaxPendingOAuthApprovals` (`1..50`), `RunChecks.DefaultTimeoutSeconds` (`5..600`), `RunChecks.MaxTimeoutSeconds` (`>= DefaultTimeoutSeconds` dan `<= 3600`), `RunChecks.MaxConcurrentProcesses` (`1..20`), `RunChecks.MaxCapturedOutputBytes` (`>= 1024`), `RunChecks.SseTailLines` (`1..1000`), `LoopBreaker.MaxMutationsPerMinute` (`1..1000`), `LoopBreaker.MaxConsecutiveFailures` (`1..100`).
  3. **Lengkapi `haspra check-config`:**
     - Jalankan `HaspraOptionsValidator`.
     - Validasi setiap `WorkspaceSeedOptions.RootPath` lewat `IWorkspacePathGuard.ValidateWorkspaceRootPath` **dan** pastikan `Directory.Exists(ws.RootPath)`.
     - Jika `SdlcBundlePath` diisi: verifikasi direktori eksis **dan** cek ketersediaan runtime `node` (`node --version` exit `0`).
     - Kembalikan exit code `0` jika semua lolos, `1` beserta daftar error terstruktur di `stderr` jika ada yang gagal.

---

## WP-6 — Tutup 100% Celah Mandatory xUnit Test Matrix (`tests/Haspra.Tests`)

Tambahkan / perbarui seluruh test berikut agar tidak ada satupun item di Bagian 3 [phase-1-foundation-security-readonly.md](./phase-1-foundation-security-readonly.md) yang kosong:

| File Test | Kasus Uji Baru yang Wajib Ditambahkan |
| :--- | :--- |
| **`MediatorAndDatabaseTests.cs`** | 1. **Pipeline Order & Shared `RequestId`:** Verifikasi urutan eksekusi `Logging → Audit(enter) → Validation → SecurityGate → Handler → Audit(persist) → Logging(end)` serta bukti `RequestId` sama antara log dan tabel `audit_entries`.<br>2. **PRAGMA Lengkap:** Tambahkan assert `PRAGMA synchronous;` == `1` (`NORMAL`) pada 6 koneksi paralel `IDbContextFactory` (bersama `journal_mode=wal`, `foreign_keys=1`, `busy_timeout=5000`).<br>3. Hapus anti-pattern `await using` pada `db.Database.GetDbConnection()`. |
| **`PathAndSecretGuardTests.cs`** | 1. **Symlink / Junction Escape (Existing & Ancestor `create`):**<br>   - File symlink di dalam workspace menuju file di luar workspace → `PATH_ESCAPE`.<br>   - **Intermediate directory symlink/junction** (`workspace/link_out/file.txt` dan `workspace/link_out/existing_sub/new.txt` dengan `allowNonExistentTarget: true`) → `PATH_ESCAPE`. *(Gunakan `Directory.CreateSymbolicLink` dengan fallback NTFS Directory Junction `mklink /J` di Windows agar selalu berjalan tanpa butuh elevated privilege!)*<br>2. **macOS Canonicalization:** Unit test `/var/folders/x` → `/private/var/folders/x`, `/tmp/demo` → `/private/tmp/demo`, termasuk casing `/Var/...` & `/TMP/...`.<br>3. **Protected System & Self-Data Dir (Bidirectional):** Test `DataDirectory`, `CacheDirectory`, parent dari `DataDirectory`, `~/.ssh`, `~/.gnupg`, `~/.aws`, dan `C:\Windows` (Windows) / `/etc`, `/proc`, `/sys`, `/dev` (Unix).<br>4. **Secret Denylist Lengkap:** Tambah test casing acak (`Appsettings.Secrets.Json`), `.pfx`, `.p12`, `.jks`, `.kdbx`, dan file `.git` (worktree file riil di disk).<br>5. **`OutputRedactor`:** Tambahkan assert redaksi untuk `haspra_rt_*` dan `haspra_secret_*`. |
| **`ReadOnlyToolsAndSpillTests.cs`** | 1. **`git_status_diff` Happy Path & Flag Injection `--`:** Buat repo Git sementara (`git init`, `git config user.email/name`, initial commit, ubah 1 file unstaged, stage 1 file staged), uji ke-4 mode (`status`, `diff_unstaged`, `diff_staged`, `diff_stat`), uji `currentBranch` & `isOnProtectedBranch`, dan uji `path: "--output=pwned.txt"` / `"-c"` tidak menyebabkan eksekusi flag atau pembuatan file liar.<br>2. **`CodeSearchEngine` Secret Leakage Regression (Windows `rg` + Fallback):** Buat file `credentials.json` & `appsettings.Secrets.json` berisi token unik di workspace; jalankan `batch_search` dan pastikan **0 match** kembali (mengunci fix bug `D:` colon & `--iglob`), plus test `ContextLines > 0`.<br>3. **`BatchSearch` & `QuickOutline` Spill Pagination:** Pastikan saat truncated `totalLines > 1`, ukuran inline UTF-8 byte `<= 8800`, dan paginasi `read_slices(spillId, 1, 5)` berhasil.<br>4. **`ReadSlices` Spill-of-a-Spill Prevention:** Request range spill > 8.8 KB mengembalikan `spillId` yang **sama** dan tidak menambah jumlah file di `<cache>/spills/`.<br>5. **`load_sdlc_context` Dual-Layout:** Uji **kedua** layout — plugin terinstall (`agents/`, `rules/`, `skills/<name>/SKILL.md`) **dan** monorepo (`plugins/antigravity-sdlc/...`).<br>6. **`SpillCacheStore` FIFO 20-File Rotation & `PurgeAll`** + **`OutlineExtractor` JSON Array & multi-language**. |
| **`DualPortAndAuthTests.cs`** *(+ file baru `AuthAndCliTests.cs` bila perlu)* | 1. **Dual-Auth Positif:** Uji **BOTH** `haspra_live_*` (Static PAT) **dan** `haspra_at_*` (OAuth Access Token) berhasil autentikasi ke `POST /mcp`.<br>2. **HTTP E2E `POST /mcp` (`ModelContextProtocol.AspNetCore` Streamable HTTP):**<br>   - Kirim header `Accept: application/json, text/event-stream`.<br>   - Panggil `tools/list` dan verifikasi schema lengkap ke-6 tool.<br>   - Panggil `tools/call` untuk **seluruh 6 read-only tool** (`list_workspaces`, `batch_search`, `quick_outline`, `read_slices`, `git_status_diff`, `load_sdlc_context`) dan verifikasi baris audit tercatat di SQLite `haspra.db`.<br>   - Panggil `tools/call` error case (mis. `.env` → `SECRET_DENIED` & paused → `HASPRA_PAUSED`) dan verifikasi respons SDK `CallToolResult` memiliki `isError: true` + JSON `{ errorCode, gate, message, retryable }`.<br>3. **Auth Lifecycle & Resilience:** Test `PreviousTokenHash` dalam & lewat grace period, hot-reload `secrets.dat` saat file berubah di disk, dan fail-fast `SecretsCorruptException` saat `secrets.dat` rusak (pastikan file rusak tidak ditimpa diam-diam).<br>4. **Hardening Tambahan:** Test `CF-Connecting-IP` tetap dipakai saat `X-Forwarded-For` juga hadir dari proxy loopback; test `:5101` menolak `Origin` lintas-origin (`403`) dan `Content-Type: text/plain` (fixed-length & chunked → `415`); test `Origin` yang terdaftar di `AllowedOrigins` diterima di `:5100`.<br>5. **CLI Subcommands:** Test `CliCommandHandler` untuk `init` (flat `config.json` + bootstrap `secrets.dat`) dan `check-config` (exit `0` untuk valid, exit `1` untuk duplicate alias / invalid root path). |

---

## WP-7 — Exit Gate Verification & Sinkronisasi Dokumen

Jalankan verifikasi final berikut dan pastikan **100% PASS**:

1. **Build & Test Zero-Warning:**
   ```bash
   dotnet build Haspra.slnx --configuration Release
   dotnet test Haspra.slnx --configuration Release --verbosity normal
   ```
   - Harus `0 Error(s)`, `0 Warning(s)` kritis, dan **100% tests PASS**.
2. **Arsitektur & Hygiene Check:**
   - Pastikan tidak ada folder `Migrations/` atau perintah EF Code-First di mana pun.
   - Pastikan arah `<ProjectReference>` tetap persis: `Core` (leaf), `Security → Core`, `Execution → Core`, `Host → Core+Security+Execution`.
   - Pastikan tidak ada `UseHttpsRedirection()` di `src/Haspra.Host/`.
   - Pastikan `AGENTS.md` tetap `<= 4 KB`.
3. **Update Dokumen Status Fase:**
   - Update [docs/phases/phase-1-foundation-security-readonly.md](./phase-1-foundation-security-readonly.md): centang seluruh checkbox `[x]` yang sudah terverifikasi dan ubah status menjadi **`Selesai — Verified`**.
   - Update tabel Roadmap di Bagian 7 [docs/Haspra Specification.md](../Haspra%20Specification.md): tandai **Fase 1** sebagai **`Selesai — Verified`** dan **Fase 2** sebagai **`Next`**.
