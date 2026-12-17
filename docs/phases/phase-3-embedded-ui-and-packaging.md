# Fase 3 — Embedded Admin UI, End-to-End Gemini Web Verification & Cross-OS Packaging

- **Status:** **In Progress — 3A & 3C Verified *(Pending Manual 3B E2E Gemini Web + Tunnel)***
- **Prasyarat:** [Fase 2](file:///d:/Kevin/www/haspra/docs/phases/phase-2-write-guardrails-approval-oauth.md) lulus 100% build & integration tests (`v0.2.3`).
- **Referensi Kontrak Penuh:** [Haspra Specification.md](file:///d:/Kevin/www/haspra/docs/Haspra%20Specification.md) (Bagian 1, 5, 6) · [Haspra Prototype Documentation.md](file:///d:/Kevin/www/haspra/docs/Haspra%20Prototype%20Documentation.md).

---

## 1. Tujuan & Batasan Scope
Memindahkan prototype yang sudah diverifikasi menjadi Embedded Admin UI produksi (`src/Haspra.Host/wwwroot/index.html` sebagai `EmbeddedResource`), memverifikasi alur penuh **Gemini Web → HTTPS Tunnel → Haspra `:5100` (OAuth 2.1 + MCP) ↔ Local Dashboard `:5101`**, dan merilis binary self-contained lintas-OS (`win-x64` unpacked bundle `haspra.exe` + `haspraw.exe`; `linux-x64`, `osx-arm64`, `osx-x64` single-file) lengkap dengan dokumentasi operasional `README.md`.

---

## 2. Deliverables & Checklist Komponen

### A. Embedded Production Admin UI (`src/Haspra.Host/wwwroot/index.html`) — **Selesai & Verified**
- [x] Porting 1:1 dari `_prototypes/haspra-dashboard-v2.html` ke `src/Haspra.Host/wwwroot/index.html` dengan **menghapus total `MockHaspraClient`, `#simulator-bar`, `#btn-toggle-sim`, dan seluruh string simulasi** *(100% AV-clean)*, sekaligus menyelesaikan seluruh perbaikan kontrak UI ↔ Backend (`deleteSessionRule`, merge full DTO pada `PUT /admin/api/workspaces/{alias}`, guard `sessionScopeOptions.length > 0`, `!= null` pada nomor baris diff & audit `outputBytes`, prefix `+`/`-`/` ` diff + nomor baris `1..N` `deletePreviewLines`, banner persisten `403 CSRF_INVALID` + tombol **Reload Page**, `try/catch` seluruh async handler, serta kompatibilitas camelCase `oAuth`/`oAuthPayload`).
- [x] Konfigurasikan `<Content Remove="wwwroot\**" />` + `<EmbeddedResource>` eksplisit (`wwwroot\index.html`, `wwwroot\css\*.css`, `wwwroot\js\**\*.js`) di `Haspra.Host.csproj` (tanpa folder `wwwroot/` lepas di output build/publish) dan sajikan 16 aset CSS/ES module melalui endpoint explicit allowlist `GET /admin/assets/{**assetPath}` khusus `:5101` (dilindungi `Host` guard, `CORP: same-origin`, dan blokir `Sec-Fetch-Site: cross-site`).
- [x] Implementasikan endpoint `GET /` pada port `:5101` (dengan defense-in-depth port guard & explicit Spec §1 route allowlist pada `:5100` di `DualPortSecurityMiddleware.cs` sehingga `GET /` & `/admin/assets/*` di `:5100` selalu `404`) + bump `/admin/api/health` ke `phase = 3` (beserta `version = HaspraVersion.DisplayVersion`) dan injeksi exact-once fail-closed 3 placeholder per-boot:
  - `<meta name="haspra-mode" content="mock" />` → `content="live"`
  - `<meta name="haspra-csrf" content="proto-csrf-nonce-20261215" />` → `content="<per-boot-256bit-nonce>"`
  - `<script type="module" src="/admin/assets/js/main.js"></script>` → `<script type="module" src="/admin/assets/js/main.js" nonce="<per-boot-csp-nonce>"></script>`
- [x] Verifikasi otomatis (`EmbeddedAdminUiTests.cs` + Node `vm.Script` + standalone HTTP probes; uji klik browser manual siap dilakukan bersama 3B):
  - **0** external HTTP/CDN requests (100% offline/localhost; hanya XML namespace `http://www.w3.org/2000/svg`).
  - **0** CSP violations (`default-src 'self'; script-src 'self' 'nonce-<boot>'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'`, nonce header == `<script nonce>`).
  - **0** JS syntax/runtime errors, zero `innerHTML`, 100% English UI (`<html lang="en">`), logo **Opsi B Hinged Hasp & Staple** di header & inline SVG favicon.
  - Banner `#banner-csrf-expired` + tombol **Reload Page** aktif saat `403 CSRF_INVALID`, SSE reconnect `event: snapshot` me-refresh UI.

### B. End-to-End Integration Verification (Gemini Web + Tunnel) — **Manual E2E Ready**
- [ ] Uji koneksi melalui Cloudflare Tunnel (`cloudflared`, `keepAliveTimeout: 120s`) atau Caddy/Nginx (`proxy_buffering off; proxy_read_timeout 180s`):
  - `GET https://<domain>/healthz` → `200 {"status":"ok"}`.
  - `GET https://<domain>/` & `GET https://<domain>/admin/api/state` → **`404`** (isolasi port terverifikasi).
  - `GET https://<domain>/.well-known/oauth-protected-resource` & `/.well-known/oauth-authorization-server` → JSON valid.
- [ ] Uji modal **Connect to an MCP server** di Gemini Web:
  - Input `MCP Server URL`, `Client ID`, `Client secret` → klik **Next**.
  - Kartu **`oauth_authorize`** muncul di `http://127.0.0.1:5101` → klik **`Approve Connection`** → redirect otomatis balik ke Gemini Web → **Connected**.
- [ ] Uji penuh 8 MCP tools dari chat Gemini Web:
  - Read-only (`list_workspaces`, `batch_search`, `quick_outline`, `read_slices` + `spillId`, `git_status_diff`, `load_sdlc_context`) → masuk Audit Trail (`ALLOWED`) & tersimpan di SQLite `haspra.db`.
  - `apply_edits` → muncul unified diff di `:5101` → `Approve Once` menulis file secara atomik (CRLF/LF terjaga); `Reject` + catatan terkirim balik ke Gemini Web.
  - `run_checks` (`dotnet test` / `verify_gate`) → masuk Active Processes → **`Force-Stop`** membunuh seluruh pohon proses tanpa zombie.
  - `Export JSONL` mengunduh riwayat audit valid dari SQLite `haspra.db`.
  - Uji Static PAT (`haspra_live_...`) melalui `curl` / MCP Inspector sebagai jalur Dual-Auth.

### C. Cross-OS Self-Contained Packaging & CI/CD — **Selesai & Verified**
- [x] Konfigurasikan platform-split packaging di `Directory.Build.props`, `Haspra.Host.csproj`, dan `Haspra.WinHost.csproj`:
  - **PE VersionInfo (`Directory.Build.props`):** `Product`, `Company`, `Authors`, `Copyright`, `Description`, `AssemblyTitle`, `RepositoryUrl`.
  - **Windows (`win-x64`):** Unpacked self-contained directory bundle (`PublishSingleFile=false`, `EnableCompressionInSingleFile=false`, `IncludeNativeLibrariesForSelfExtract=false`, `IsTransformWebConfigDisabled=true`) berisi `haspra.exe` (Console CLI), `haspraw.exe` (native `WinExe` background host, `PE_Subsystem=2`), `e_sqlite3.dll`, dan runtime DLL (nol ekstraksi ke `%TEMP%`, nol `wwwroot/`, nol `web.config`).
  - **Linux & macOS (`linux-x64`, `osx-arm64`, `osx-x64`):** Single-file self-contained (`PublishSingleFile=true`, `IncludeNativeLibrariesForSelfExtract=true`, `EnableCompressionInSingleFile=true`).
- [x] Verifikasi publish & uji jalankan binary standalone di direktori kosong terpisah (tanpa folder `wwwroot/` di sebelahnya):
  - `dotnet publish src/Haspra.Host` & `src/Haspra.WinHost -c Release -r win-x64 -o dist/win-x64` → `haspra-win-x64-bundle.zip` (`haspra.exe` CUI + `haspraw.exe` GUI WinExe + `e_sqlite3.dll` unpacked, zero `wwwroot/`, zero `web.config`, PE `FileDescription`/`Product`/`Company` lengkap).
  - `dotnet publish src/Haspra.Host -c Release -r linux-x64` → `haspra` (`53.05 MB`, zero `wwwroot/`).
  - Workflow GitHub Actions release matrix `.github/workflows/release.yml` (`haspra-win-x64-bundle.zip`, `haspra-linux-x64.tar.gz`, `haspra-osx-arm64.tar.gz`, `haspra-osx-x64.tar.gz` + `SHA256SUMS.txt`).
- [x] Tulis `README.md` operasional ringkas: instalasi binary, first-run bootstrap, setup Cloudflare Tunnel / Caddy / Nginx + `systemd` (Linux VPS) + SSH tunnel `:5101`, panduan connect Gemini Web OAuth 2.1, serta troubleshooting macOS (`codesign` / `xattr`).

---

## 3. Definition of Done (Exit Gate Fase 3 / Release v1.0)
- [x] Single-file binary berjalan mandiri saat disalin ke direktori kosong (embedded UI `:5101` tampil normal, `config.json` + `secrets.dat` + `haspra.db` terbentuk di OS Data Dir masing-masing).
- [x] Zero external CDN requests, strict CSP pass, zero mock/AV strings pada binary produksi & `wwwroot/index.html`.
- [ ] E2E manual Gemini Web OAuth 2.1 (`Access 24h · Refresh 30d`), read-only tools, `apply_edits` diff approval, `run_checks` + `Force-Stop`, dan `Export JSONL` via HTTPS Tunnel publik *(terverifikasi otomatis secara lokal di xUnit 554/554; tinggal verifikasi klik manual di Gemini Web sebelum tag `v1.0.0`)*.
- [x] `dotnet test Haspra.slnx` (**554/554 PASS**, 0 warning, 0 error) & audit QA/Security **`[PASS]`**.
