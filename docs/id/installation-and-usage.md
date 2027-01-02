# Panduan Instalasi & Pemakaian MCP Haspra

[English](../en/installation-and-usage.md) · **Bahasa Indonesia** · [Portal Dokumentasi Online](https://kevinap29.github.io/haspra/id/docs/quick-start/) · [Demo Interaktif](https://kevinap29.github.io/haspra/demo/)

Panduan ringkas 3-langkah untuk menginstal, menjalankan otomatis di background, meng-update, serta menghubungkan **Haspra** ke **Gemini Web (OAuth 2.1)** maupun client MCP lain (**Static PAT**) di **Windows**, **Linux VPS**, dan **macOS**.

---

## Arsitektur Singkat (Dual-Port)

```mermaid
flowchart LR
    GW["Gemini Web / MCP Client"] -->|"HTTPS (OAuth 2.1 / Static PAT)"| T["Cloudflare Tunnel / Caddy / Nginx"]
    T -->|"HTTP :5100 ONLY"| MCP["Haspra MCP + OAuth 2.1 (127.0.0.1:5100)"]
    MCP -->|"Gate 1-5 + SQLite WAL"| WS["Allowlisted Local Workspaces"]
    USER["Browser Lokal / SSH Tunnel"] -->|"Localhost ONLY (CSRF + Strict CSP)"| UI["Haspra Admin Dashboard (127.0.0.1:5101)"]
    UI <-->|"REST + SSE Live Stream"| MCP
```

- **Port `:5100` (Publik via HTTPS Tunnel / Reverse Proxy):** Hanya membuka `/mcp`, `/healthz`, `/.well-known/oauth-*`, dan `/oauth/*`. Semua rute lain termasuk `/` dan `/admin/*` selalu **`404`**.
- **Port `:5101` (Localhost-Only):** Admin Dashboard UI (tertanam di dalam binary), REST API, dan SSE Live Stream. **Jangan pernah** diekspos ke internet publik.

---

## Quick Start: Cuma 3 Perintah

### Langkah 1 — Install Binary (1-Liner, SHA-256 Verified)

Rilis Haspra bersifat **self-contained** (tidak butuh `.NET Runtime`, tidak butuh folder `wwwroot/`, sudah membawa SQLite `e_sqlite3`): **Windows (`win-x64`)** memakai paket direktori unpacked `haspra-win-x64-bundle.zip` (`haspra.exe` CLI + `haspraw.exe` daemon native WinExe + runtime DLL tanpa ekstraksi ke `%TEMP%`), sedangkan **Linux & macOS** memakai binary single-file `.tar.gz`. Script installer otomatis mengunduh rilis terbaru dari GitHub Releases, memverifikasi `SHA256SUMS.txt`, dan memasangnya ke `PATH`.

#### Windows (PowerShell)
```powershell
irm https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.ps1 | iex
```
*(Terpasang ke `%LOCALAPPDATA%\Haspra\bin\` — berisi `haspra.exe`, `haspraw.exe`, `e_sqlite3.dll`, dan runtime DLL — lalu otomatis ditambahkan ke User `PATH`.)*

#### Linux / macOS
```bash
curl -fsSL https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.sh | bash
```
*(Terpasang ke `~/.local/bin/haspra` atau `/usr/local/bin/haspra` bila dijalankan sebagai root; di macOS otomatis menjalankan `xattr -dr com.apple.quarantine` dan `codesign --force --sign -`.)*

> **Install versi tertentu / folder custom:** Set env var `HASPRA_VERSION=v1.0.0` atau `HASPRA_INSTALL_DIR=...` sebelum menjalankan installer, atau unduh manual dari halaman [GitHub Releases](https://github.com/kevinap29/haspra/releases).

---

### Langkah 2 — Konfigurasi Interaktif (`haspra setup`)

Tidak perlu edit `config.json` atau `~/.cloudflared/config.yml` manual. Cukup jalankan:

```bash
haspra setup
```

Wizard interaktif ini menuntun Anda mengisi:
1. **Domain HTTPS publik** (mis. `haspra.example.com`) → otomatis mengisi `publicMcpUrl` dan `allowedHosts` di `config.json`.
2. **Mode Tunnel / Reverse Proxy:**
   - **`[1] Cloudflare Named Tunnel`** → otomatis mendeteksi `<uuid>.json` di `~/.cloudflared`, mengatur `trustCloudflareHeaders: true`, dan langsung membuatkan `~/.cloudflared/config.yml` (`keepAliveTimeout: 120s`, `http://127.0.0.1:5100`, fallback `404`). *(Pastikan sebelumnya sudah 1x menjalankan `cloudflared tunnel login`, `cloudflared tunnel create <nama>`, dan `cloudflared tunnel route dns <nama> <domain>`.)*
   - **`[2] Cloudflare Quick Tunnel`** → untuk testing cepat tanpa domain (`cloudflared tunnel --url http://127.0.0.1:5100`).
   - **`[3] Caddy / Nginx / Reverse Proxy`** → mengatur `trustCloudflareHeaders: false` (lihat contoh config lengkap di [README.id.md](../../README.id.md#eksposur-https-publik-hanya-5100)).
3. **Workspace pertama (opsional):** Daftarkan alias + path lokal (divalidasi langsung oleh Gate 2 `IWorkspacePathGuard`).
4. **SDLC Guardrail Bundle (`--sdlc-bundle builtin|none|<path>`):** Instalasi baru (`haspra init` / `haspra setup`) mengaktifkan **Built-In Embedded SDLC Pack** secara default (**tanpa Node.js** — 11 agents, 4 rules, 5 skills, `BuiltInSdlcGuardrailEvaluator` C# native, dan `verify_gate` native). Prioritas resolusi adalah `Custom SdlcBundlePath > Built-In Pack > SilentSkip`:
   - **Built-In Pack (`--sdlc-bundle builtin`, default instalasi baru):** Langsung aktif tanpa repo eksternal maupun Node.js.
   - **Bundel Lokal Kustom (`--sdlc-bundle <path>`):** Arahkan ke folder kustom mana pun (termasuk `"~/.gemini"`) yang menyediakan struktur kontrak (`hooks/sdlc-guardrails.mjs`, `scripts/verify-gate.mjs`, dan/atau `agents/*.md`, `rules/*.md`, `skills/*/SKILL.md`).
   - **SilentSkip (`--sdlc-bundle none`):** Menonaktifkan hook/konteks SDLC sambil mempertahankan seluruh 5 gerbang keamanan inti.
   *(Catatan keamanan: `~/.gemini` aman dipakai sebagai `sdlcBundlePath`, tetapi jangan pernah daftarkan `~/.gemini` sebagai workspace biasa.)*
5. **Inisialisasi Kredensial (`secrets.dat`):** Mencetak 3 kredensial sekali tampil (**`OAuth Client ID`**, **`OAuth Client Secret`**, **`Static Bearer PAT`**) bila baru pertama kali dibuat.

Verifikasi opsional kapan saja (`hooks/sdlc-guardrails.mjs` hilang → error `exit 1`; `scripts/verify-gate.mjs` hilang → warning `exit 0`):
```bash
haspra check-config
```

---

### Langkah 3 — Jalankan Sebagai Layanan Background (`haspra service install`)

#### Windows (Task Scheduler + Native WinExe `haspraw.exe`)
```powershell
haspra service install
```
*(Membuat logon task yang menjalankan `WinExe` native `haspraw.exe` — tanpa jendela konsol, tanpa `conhost.exe`, tanpa perlu Admin/UAC. Untuk menjalankan Cloudflare Named Tunnel di background, disarankan memakai `cloudflared service install` resmi Cloudflare atau flag `--with-tunnel <tunnel-name-or-uuid>`.)*

#### Linux VPS (`systemd`)
```bash
# System-wide service (otomatis berjalan sebagai SUDO_USER, tidak pernah sebagai root):
sudo haspra service install

# Atau rootless (tanpa sudo):
haspra service install --user
```
Akses Dashboard `:5101` di VPS dari laptop Anda lewat SSH port-forwarding:
```bash
ssh -N -L 5101:127.0.0.1:5101 user@your-vps
```

#### macOS (`launchd`)
```bash
haspra service install
```

> **Ingin melihat file XML / systemd unit / plist sebelum dipasang?** Tambahkan flag `--dry-run` (`haspra service install --dry-run`).

---

## Update Aplikasi Saat Ada Release Baru (`haspra update`)

Demi keamanan, **daemon Haspra yang sedang berjalan tetap 100% offline** dan tidak pernah diam-diam mengunduh/mengeksekusi binary di background. Saat ada rilis baru di GitHub Releases, upgrade cukup **1 perintah**:

```bash
# Cek apakah ada versi baru (tanpa download):
haspra update --check

# Download, verifikasi SHA-256 wajib terhadap SHA256SUMS.txt, ganti binary secara atomik, & otomatis restart service jika terpasang:
haspra update

# Lewati restart otomatis, atau paksa restart meski versi sudah up to date:
haspra update --no-restart
haspra update --restart
```

- **Graceful shutdown, verifikasi versi, & manifest-tracked swap (Windows):** `haspra service restart`, `haspra update`, dan `scripts/install.ps1` menghentikan daemon Windows secara kooperatif lewat `EventWaitHandle` (`Local\Haspra.Daemon.Shutdown.<hash>`, tanpa `OpenProcess`/`Stop-Process`), menukar bundle multi-file secara atomik berbasis `.haspra-bundle-manifest.json` (menjaga file lain di folder yang sama & anti-junction `ReparsePoint`), lalu memverifikasi versi live melalui `:5101/admin/api/health` (fallback `/admin/api/state`).
- **Keamanan berlapis:** Hanya mengunduh lewat HTTPS dari host GitHub resmi (termasuk validasi setiap redirect), verifikasi SHA-256 constant-time (`FixedTimeEquals`) terhadap `SHA256SUMS.txt`, proteksi Zip-Slip, dan rollback otomatis jika gagal swap di Windows.
- **Cek versi terpasang:** `haspra --version`.

---

## Verifikasi Tunnel Sebelum Connect ke Klien MCP

Ganti `<domain>` dengan domain tunnel Anda:

```powershell
# 1. Healthcheck publik -> wajib 200 {"status":"ok"}
curl.exe -i https://<domain>/healthz

# 2. Isolasi port Admin -> keduanya WAJIB 404 Not Found
curl.exe -i https://<domain>/
curl.exe -i https://<domain>/admin/api/state

# 3. OAuth 2.1 Discovery -> keduanya wajib 200 JSON valid
curl.exe -i https://<domain>/.well-known/oauth-protected-resource
curl.exe -i https://<domain>/.well-known/oauth-authorization-server
```

> **Catatan Cloudflare:** Jangan pasang **Cloudflare Access (Zero Trust login screen)** di subdomain Haspra karena klien MCP memanggil `/.well-known/*`, `/oauth/token`, dan `/mcp` secara server-to-server.

---

## Menggunakan Admin Dashboard (`http://127.0.0.1:5101`)

Buka **`http://127.0.0.1:5101`** di browser lokal *(di Edge/Chrome Anda juga bisa klik **Install this site as an app** untuk membukanya sebagai jendela aplikasi mandiri)*.

### 1. Aktifkan Desktop Approval Alerts (Agar Tidak Pernah Kena Timeout!)
- Klik tombol **`Alerts: OFF`** di pojok kanan atas header → izinkan notifikasi browser → berubah menjadi **`Alerts: ON`**.
- Setiap kali klien MCP mengirim request `apply_edits`, `run_checks`, atau `oauth_authorize` baru saat tab `:5101` sedang di belakang layar:
  - Judul tab langsung berubah menjadi **`(1) Pending — Haspra`**.
  - Muncul **OS Toast Notification** (klik notifikasi langsung memfokuskan browser ke tab **Live Console**).
  - Notifikasi otomatis tertutup begitu request selesai di-approve/reject.

### 2. Kelola Workspace (Tab `Workspaces & Security`)
- Klik **`+ Add Workspace`** (hot-reload tanpa restart Haspra):
  - **Logical Alias:** `^[a-z0-9][a-z0-9-]{1,31}$` (AI hanya melihat alias, bukan path disk).
  - **Policy:** `AskApprove` (read-only otomatis, tulis/CLI lewat approval) atau `ReadOnly`.
  - **Auto-Approve Override:** `FollowGlobal` | `AlwaysAsk` | `Safe`.
  - **Protected Branches:** Default `main, master, production` (mutasi file di branch ini diblokir di Gate 2 — pindah ke branch fitur saat mengedit kode).
- **Konfigurasi Live `SDLC Guardrail Bundle`:** Klik tombol **`Configure`** pada baris `SDLC Guardrail Bundle` di kartu **Gate 2 Hard Security Boundaries** untuk mengganti `SdlcBundlePath` secara langsung (termasuk tombol cepat `Use ~/.gemini`, `Clear (SilentSkip)`, dan `Test Path`). Perubahan langsung aktif (*live apply*) dan tersimpan atomik ke `config.json` tanpa restart daemon.

### 3. Kontrol Harian (Tab `Live Console`)
- **Shortcut Keyboard Approval (kartu teratas):** `A` (*Approve Once*), `S` (*Approve for Session*, otomatis nonaktif pada OAuth/`DELETE`/file manifest `.csproj`/`package.json`/command tanpa subcommand), `R` (*Reject* + catatan koreksi untuk klien MCP).
- **Auto-Approve (`OFF` / `Safe` / `Full`):** Default selalu `OFF` tiap boot; `Safe` hanya meloloskan edit non-manifest & check standar (`dotnet build/test/format`, `npm test/run check|lint|test|build`, `verify_gate`); `oauth_authorize` **tidak pernah** auto-approved.
- **Loop Breaker & Panic Button:** Loop Breaker otomatis mematikan Auto-Approve ke `OFF` setelah `>10` mutasi/60s atau `3` gagal beruntun; klik **`Pause All Calls`** untuk memblokir seluruh panggilan MCP seketika.
- **Active Processes & Audit Trail:** Klik **`Force-Stop`** untuk membunuh pohon proses CLI (`WindowsJobObject` / POSIX process group) dan **`Export JSONL`** untuk mengunduh riwayat audit dari SQLite `haspra.db`.
- **Setelah Restart Daemon:** Jika tab lama menerima `403 CSRF_INVALID`, klik tombol **`Reload Page`** pada banner merah persisten.

---

## Menghubungkan Client MCP

### A. Gemini Web (OAuth 2.1 + PKCE — Disarankan)
1. Buka **`http://127.0.0.1:5101`** → **Workspaces & Security** → kartu **Gemini Web OAuth 2.1 Connector** (klik **Rotate Client Secret (10m Grace)** jika lupa secret).
2. Di **Gemini Web**, buka **Connect to an MCP server**, masukkan **MCP Server URL** (`https://<domain>/mcp`), **Client ID**, & **Client secret** → klik **Next**.
3. Di tab Dashboard **`http://127.0.0.1:5101`**, muncul kartu **`oauth_authorize`** → verifikasi `Client ID`, `Redirect Host`, `PKCE: S256`, & `Source IP` → klik **`Approve Connection`**.
4. Browser otomatis redirect balik ke Gemini Web → status **Connected** (`Access 24h`, `Refresh 30d` auto-rotate).

#### Mengaktifkan Alur SDLC di Gemini Web (Pasang Skill — Disarankan)
Haspra memisahkan **Hard Guardrail** dan **Soft Orchestration** sehingga server tidak mengunci Anda ke satu metodologi SDLC tertentu:
- **Hard Guardrail (Otomatis di Gate 2):** Saat `SdlcBundlePath` tertaut, `sdlc-guardrails.mjs`, kunci protected branch, dan `run_checks(preset: "verify_gate")` otomatis ditegakkan di host lokal tanpa perlu konfigurasi sisi klien.
- **Soft Orchestration (Pasang Skill):** Karena klien AI cloud membuka setiap chat baru tanpa otomatis membaca file workflow lokal Anda, pasang skill bundle-agnostic bawaan Haspra ([`docs/skills/haspra-workspace-lead.md`](../skills/haspra-workspace-lead.md)) di **Gemini Web → Skills**:
  1. Buka **`http://127.0.0.1:5101`** → **Workspaces & Security** → kartu **Gemini Web OAuth 2.1 Connector**.
  2. Klik **`Copy Skill`** (atau **`Preview`** untuk melihat Markdown tertanam offline) lalu tempel ke Skill baru di Gemini Web.
  3. Di setiap tugas `@Haspra`, skill ini otomatis memanggil `list_workspaces` dan `load_sdlc_context(category: "catalog")`:
     - **`SilentSkip` (tanpa bundle):** Mengikuti `AGENTS.md`, `README.md`, dan manifest build/test bawaan tiap repo.
     - **Bundle SDLC custom atau repo pendamping tertaut:** Menemukan dan memuat `agents`, `rules`, dan `skills` aktual yang dikembalikan katalog lokal Anda, serta memakai `verify_gate` saat `hasVerifyGate: true`.

Contoh prompt harian setelah terhubung:
```text
@Haspra analisa workspace my-app dan buatkan rencana penambahan rate limiting di endpoint login.
@Haspra perbaiki unit test yang gagal di workspace my-app lalu verifikasi lewat run_checks.
```

### B. Client Static Bearer PAT (CLI / Cursor / Antigravity / `curl`)
```powershell
curl.exe -sS https://<domain>/mcp `
  -H "Authorization: Bearer haspra_live_<token-anda>" `
  -H "Content-Type: application/json" `
  -H "Accept: application/json, text/event-stream" `
  -d "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}"
```

Konfigurasi Streamable HTTP JSON:
```json
{
  "mcpServers": {
    "haspra": {
      "url": "https://<domain>/mcp",
      "headers": {
        "Authorization": "Bearer haspra_live_<token-anda>"
      }
    }
  }
}
```

---

## Referensi 8 MCP Tools

| Tool | Kategori | Parameter Utama | Perilaku Keamanan |
| :--- | :--- | :--- | :--- |
| **`list_workspaces`** | Read-Only | *(tanpa parameter)* | Otomatis `ALLOWED`; daftar workspace aktif, policy, branch Git, & status protected branch. |
| **`batch_search`** | Read-Only | `workspace`, `queries` (`1..20`: `type`=`text`\|`regex`\|`glob`, `pattern`, `path?`, `outputMode?`) | Otomatis `ALLOWED`; patuh `.gitignore` & Hard Secret Denylist; cap `8.8 KB` (+ `spillId`). |
| **`quick_outline`** | Read-Only | `workspace`, `paths` (`1..30` path relatif) | Otomatis `ALLOWED`; ringkasan simbol `[startLine, endLine]` dalam budget `8.8 KB`. |
| **`read_slices`** | Read-Only | (`workspace` + `slices`: `1..20`) **XOR** (`spillId`, `startLine?`, `endLine?`) | Otomatis `ALLOWED`; baca range baris spesifik atau paginasi `spillId`. |
| **`git_status_diff`** | Read-Only | `workspace`, `mode` (`status`\|`diff_unstaged`\|`diff_staged`\|`diff_stat`), `path?` | Otomatis `ALLOWED`; read-only git dengan redaksi secret. |
| **`load_sdlc_context`** | Read-Only | `category` (`catalog`\|`agent`\|`rule`\|`skill`), `name?` *(kosongkan untuk `catalog`)* | Otomatis `ALLOWED`; mengembalikan daftar `agents`/`rules`/`skills` + `hasVerifyGate` (`catalog`) atau baca markdown dari `SdlcBundlePath` (`silent_skip` jika kosong). |
| **`apply_edits`** | Mutasi | `workspace`, `edits` (`1..50`: `path`, `op`=`edit`\|`create`\|`overwrite`\|`delete`, `content?`, `hunks?`), `dryRun?` | `dryRun: true` hanya preview diff (`ALLOWED`). `dryRun: false` lewat Gate 2–5 (TOCTOU SHA-256 + diff approval `:5101` + rollback atomik). |
| **`run_checks`** | Eksekusi CLI | `workspace`, (`preset: "verify_gate"`, `presetFlags?`) **XOR** (`executable`: `dotnet`\|`npm`\|`node`\|`python`\|`git`, `arguments?`), `cwd?`, `timeoutSeconds?` | Direct `ArgumentList` tanpa shell, scrubbed env, lewat `SdlcGuardrailBridge` + Gate 3–5 + `Force-Stop`. |

---

## Lokasi Data Directory & Troubleshooting

| OS | Data Directory (`config.json`, `secrets.dat`, `haspra.db`) | Cache / Spills |
| :--- | :--- | :--- |
| **Windows** | `%LOCALAPPDATA%\Haspra` | `%LOCALAPPDATA%\Haspra\cache\spills` |
| **Linux** | `${XDG_CONFIG_HOME:-~/.config}/haspra` | `${XDG_CACHE_HOME:-~/.cache}/haspra/spills` |
| **macOS** | `~/Library/Application Support/Haspra` | `~/Library/Caches/Haspra/spills` |

| Gejala / Error | Penyebab | Solusi |
| :--- | :--- | :--- |
| `DEADLINE_EXCEEDED` di Gemini Web | Approval di `:5101` terlalu lama tidak diklik (~60s client timeout). | Aktifkan tombol **`Alerts: ON`** di `:5101` agar muncul OS Toast Notification, atau gunakan **Approve for Session** / **Auto-Approve: Safe**. |
| `400 VALIDATION_FAILED` (`Host header ...`) | Hostname tunnel belum ada di `allowedHosts`. | Jalankan `haspra setup` ulang atau tambah domain ke `allowedHosts` di `config.json`, lalu restart service. |
| `403 CSRF_INVALID` di `:5101` | Daemon baru restart sehingga CSRF nonce berubah. | Klik tombol **`Reload Page`** pada banner merah. |
| `429 Too Many Requests` (`Retry-After: 60`) | `>10` gagal auth dalam `60s` dari IP sama. | Tunggu 60 detik, cek secret/token, pastikan `trustCloudflareHeaders` sesuai proxy. |
| `PROTECTED_BRANCH` pada `apply_edits` | Repo sedang di branch `main`/`master`/`production`. | Pindah ke branch fitur (`git checkout -b ...`) atau sesuaikan `ProtectedBranches` di Edit Workspace. |
| `GUARDRAIL_BLOCKED` / `PATH_ESCAPE` | Command/path melanggar Gate 2 (`.git`, `.env`, secret files, DB CLI, shell injection). | Gate 2 tidak dapat dimatikan (by design). |
| macOS `SIGKILL` / Gatekeeper block | Binary belum ad-hoc signed / kena quarantine. | Gunakan `scripts/install.sh` (otomatis), atau jalankan `xattr -dr com.apple.quarantine ./haspra && codesign --force --sign - ./haspra`. |
