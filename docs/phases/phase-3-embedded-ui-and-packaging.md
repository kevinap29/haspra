# Fase 3 — Embedded Admin UI, End-to-End Gemini Web Verification & Cross-OS Packaging

- **Status:** **Planned**
- **Prasyarat:** [Fase 2](file:///d:/Kevin/www/haspra/docs/phases/phase-2-write-guardrails-approval-oauth.md) lulus 100% build & integration tests.
- **Referensi Kontrak Penuh:** [Haspra Specification.md](file:///d:/Kevin/www/haspra/docs/Haspra%20Specification.md) (Bagian 1, 5, 6) · [Haspra Prototype Documentation.md](file:///d:/Kevin/www/haspra/docs/Haspra%20Prototype%20Documentation.md).

---

## 1. Tujuan & Batasan Scope
Memindahkan prototype yang sudah diverifikasi menjadi Embedded Admin UI produksi (`src/Haspra.Host/wwwroot/index.html` sebagai `EmbeddedResource`), memverifikasi alur penuh **Gemini Web → HTTPS Tunnel → Haspra `:5100` (OAuth 2.1 + MCP) ↔ Local Dashboard `:5101`**, dan merilis single-file native binary lintas-OS (`win-x64`, `linux-x64`, `osx-arm64`, `osx-x64`) lengkap dengan dokumentasi operasional `README.md`.

---

## 2. Deliverables & Checklist Komponen

### A. Embedded Production Admin UI (`src/Haspra.Host/wwwroot/index.html`)
- [ ] Porting 1:1 dari `_prototypes/haspra-dashboard-v2.html` ke `src/Haspra.Host/wwwroot/index.html` dengan **menghapus `MockHaspraClient` & `#simulator-bar`** *(atau memastikan build produksi hanya membawa `LiveHaspraClient` sehingga binary bersih 100% dari string simulasi & bebas false-positive AV!)*.
- [ ] Konfigurasikan `<EmbeddedResource Include="wwwroot\index.html" />` di `Haspra.Host.csproj`.
- [ ] Implementasikan endpoint `GET /` pada port `:5101` yang membaca stream resource dan menyuntikkan 3 placeholder deterministik per-boot:
  - `<meta name="haspra-mode" content="mock" />` → `content="live"`
  - `<meta name="haspra-csrf" content="proto-csrf-nonce-20261215" />` → `content="<per-boot-256bit-nonce>"`
  - `<script>` → `<script nonce="<per-boot-csp-nonce>">`
- [ ] Verifikasi di browser (DevTools Network & Console):
  - **0** external HTTP/CDN requests (100% offline/localhost).
  - **0** CSP violations (`default-src 'self'; script-src 'self' 'nonce-<boot>'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'`).
  - **0** JS console errors, 100% English UI (`<html lang="en">`), logo **Opsi B Hinged Hasp & Staple** tampil tajam di header & favicon.
  - Uji SSE live reconnect pasca restart daemon (`event: snapshot` otomatis me-refresh UI & `403 CSRF_INVALID` menampilkan pesan refresh yang jelas).

### B. End-to-End Integration Verification (Gemini Web + Tunnel)
- [ ] Uji koneksi melalui Cloudflare Tunnel (`cloudflared`, `keepAliveTimeout: 120s`) atau Caddy/Nginx (`proxy_buffering off; proxy_read_timeout 180s`):
  - `GET https://<domain>/healthz` → `200 {"status":"ok"}`.
  - `GET https://<domain>/admin/api/state` → **`404`** (isolasi port terverifikasi).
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

### C. Cross-OS Self-Contained Single-File Packaging & CI/CD
- [ ] Konfigurasikan `Haspra.Host.csproj`:
  - `<PublishSingleFile>true</PublishSingleFile>`
  - `<SelfContained>true</SelfContained>`
  - `<IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>` *(native SQLite `e_sqlite3` lintas OS)*
  - `<EnableCompressionInSingleFile>true</EnableCompressionInSingleFile>`
- [ ] Verifikasi publish & uji jalankan binary standalone di direktori terpisah (tanpa folder `wwwroot/` di sebelahnya!):
  - `dotnet publish src/Haspra.Host -c Release -r win-x64` → `haspra.exe`
  - `dotnet publish src/Haspra.Host -c Release -r linux-x64` → `haspra`
  - Siap build ke `osx-arm64` & `osx-x64` (opsional GitHub Actions release matrix `win-x64`, `linux-x64`, `osx-arm64`, `osx-x64`).
- [ ] Tulis `README.md` operasional ringkas: instalasi binary, first-run bootstrap, setup Cloudflare Tunnel / Caddy / Nginx + `systemd` (Linux VPS) + SSH tunnel `:5101`, panduan connect Gemini Web OAuth 2.1, serta troubleshooting macOS (`codesign` / `xattr`).

---

## 3. Definition of Done (Exit Gate Fase 3 / Release v1.0)
- [ ] Single-file binary berjalan mandiri saat disalin ke direktori kosong (embedded UI `:5101` tampil normal, `haspra.db` + `secrets.dat` + `config.json` terbentuk di OS Data Dir masing-masing).
- [ ] Zero external CDN requests, strict CSP pass, zero AV false positive pada binary produksi & `wwwroot/index.html`.
- [ ] E2E Gemini Web OAuth 2.1 (`Access 24h · Refresh 30d`), read-only tools, `apply_edits` diff approval, `run_checks` + `Force-Stop`, dan `Export JSONL` terverifikasi sukses.
- [ ] `dotnet test Haspra.slnx` & `verify-gate.mjs` **100% PASS**.
