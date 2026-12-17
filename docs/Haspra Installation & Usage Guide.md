# Panduan Instalasi & Pemakaian MCP Haspra

Panduan ringkas 3-langkah untuk menginstal, menjalankan otomatis di background, meng-update, serta menghubungkan **Haspra** ke **Gemini Web (OAuth 2.1)** maupun client MCP lain (**Static PAT**) di **Windows Laptop**, **Linux VPS**, dan **macOS**.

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

- **Port `:5100` (Publik via HTTPS Tunnel):** Hanya membuka `/mcp`, `/healthz`, `/.well-known/oauth-*`, dan `/oauth/*`. Semua rute lain termasuk `/` dan `/admin/*` selalu **`404`**.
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

#### Jika Repo Bersifat Private (Owner / Collaborator dengan Akses `Read`)

##### Cara Membuat Fine-Grained PAT (`github_pat_...`) di GitHub
Setiap user (owner maupun collaborator yang sudah diberi akses **Read** ke repo `kevinap29/haspra`) wajib membuat token dari **akun GitHub masing-masing** *(jangan pernah share PAT antar user)*:

1. Login ke GitHub, klik foto profil di pojok kanan atas → **Settings** → **Developer settings** *(paling bawah di sidebar kiri)* → **Personal access tokens** → **Fine-grained tokens** *(atau buka langsung `https://github.com/settings/personal-access-tokens/new`)*.
2. Klik **Generate new token**, lalu isi:
   - **Token name:** mis. `haspra-release-read`
   - **Expiration:** pilih masa berlaku (mis. 90 hari / custom)
   - **Resource owner:** pilih akun pemilik repo (`kevinap29`, atau akun lo sendiri bila repo ada di akun lo; pastikan collaborator sudah menerima undangan repo terlebih dulu)
   - **Repository access:** pilih **Only select repositories** → pilih **`kevinap29/haspra`**
   - **Permissions → Repository permissions → Contents:** ubah ke **`Read-only`** *(otomatis mengaktifkan `Metadata: Read-only`; tidak perlu izin lain)*
3. Klik **Generate token**, lalu langsung **copy** string yang berawalan **`github_pat_...`** *(hanya ditampilkan 1 kali)*.

##### Jalankan Installer dengan Token Tersebut
Set environment variable `HASPRA_GITHUB_TOKEN` (atau `GITHUB_TOKEN` / `GH_TOKEN`) pada sesi terminal, lalu jalankan installer:

- **Windows (PowerShell):**
  ```powershell
  $env:GITHUB_TOKEN = "github_pat_..."
  irm https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.ps1 -Headers @{ Authorization = "Bearer $env:GITHUB_TOKEN" } | iex
  ```
- **Linux / macOS:**
  ```bash
  export GITHUB_TOKEN="github_pat_..."
  printf 'header = "Authorization: Bearer %s"\n' "$GITHUB_TOKEN" | curl -fsSL --proto '=https' --tlsv1.2 -K - https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.sh | bash
  ```

> **Tips untuk `haspra update` nanti:** Saat ingin mengecek/install rilis baru di repo private, cukup set `$env:GITHUB_TOKEN = "github_pat_..."` (Windows) atau `export GITHUB_TOKEN="github_pat_..."` (Linux/macOS) di terminal lalu jalankan `haspra update` (otomatis restart daemon jika terpasang; tambah `--no-restart` untuk lewati, atau `--restart` untuk paksa restart meski sudah *up to date*). *(Installer & `haspra update` otomatis mengambil via `assets[].url` dan men-strip header `Authorization` saat redirect `302` ke CDN GitHub.)*

---

### Langkah 2 — Konfigurasi Interaktif (`haspra setup`)

Tidak perlu lagi edit `config.json` atau `~/.cloudflared/config.yml` manual. Cukup jalankan:

```bash
haspra setup
```

Wizard interaktif ini akan menuntun lo mengisi:
1. **Domain HTTPS publik** (mis. `haspra.domainlo.com`) → otomatis mengisi `publicMcpUrl` dan `allowedHosts` di `config.json`.
2. **Mode Tunnel / Reverse Proxy:**
   - **`[1] Cloudflare Named Tunnel`** → otomatis mendeteksi `<uuid>.json` di `~/.cloudflared`, mengatur `trustCloudflareHeaders: true`, dan langsung membuatkan `~/.cloudflared/config.yml` (`keepAliveTimeout: 120s`, `http://127.0.0.1:5100`, fallback `404`). *(Pastikan sebelumnya sudah 1x menjalankan `cloudflared tunnel login`, `cloudflared tunnel create <nama>`, dan `cloudflared tunnel route dns <nama> <domain>`.)*
   - **`[2] Cloudflare Quick Tunnel`** → untuk testing cepat tanpa domain (`cloudflared tunnel --url http://127.0.0.1:5100`).
   - **`[3] Caddy / Nginx / Reverse Proxy`** → mengatur `trustCloudflareHeaders: false` (lihat contoh config di [README.md](../README.md)).
3. **Workspace pertama (opsional):** Daftarkan alias + path lokal (divalidasi langsung oleh Gate 2 `IWorkspacePathGuard`).
4. **Antigravity SDLC Bundle (opsional, 100% lokal & lintas OS):** `haspra setup` otomatis mendeteksi `~/.gemini` jika sudah terpasang plugin `antigravity-sdlc` dan menyimpan path portabel **`"~/.gemini"`** (atau masukkan path clone repo `antigravity-custom-agents`, atau `none` untuk mode `SilentSkip`). Haspra mendukung 3 layout sekaligus: flat (`<root>/hooks/...`), monorepo (`<root>/plugins/antigravity-sdlc/...` + `<root>/agents/...`), dan instalasi Antigravity (`<root>/config/plugins/antigravity-sdlc/...` + `<root>/config/agents/...` atau `<root>/antigravity/agents/...`). *(Catatan keamanan: aman dipakai sebagai `sdlcBundlePath`, tetapi jangan pernah daftarkan `~/.gemini` sebagai workspace biasa.)*
5. **Inisialisasi Kredensial (`secrets.dat`):** Mencetak 3 kredensial sekali tampil (**`OAuth Client ID`**, **`OAuth Client Secret`**, **`Static Bearer PAT`**) bila baru pertama kali dibuat.

Verifikasi opsional kapan saja (`hooks/sdlc-guardrails.mjs` hilang → error `exit 1`; `scripts/verify-gate.mjs` hilang → warning `exit 0`):
```bash
haspra check-config
```

---

### Langkah 3 — Jalankan Otomatis di Background (`haspra service install`)

Tidak perlu lagi membuka 2 jendela terminal setiap kali ingin memakai Haspra!

#### Windows Laptop *(tanpa perlu Administrator / UAC — berjalan native tanpa jendela console lewat `haspraw.exe` WinExe, tanpa `conhost.exe --headless` dan `<Hidden>false</Hidden>`)*
```powershell
# Jalankan Haspra daemon di background:
haspra service install

# Opsional: daftarkan task Cloudflare Named Tunnel (untuk tunnel tanpa jendela console di Windows, disarankan pakai 'cloudflared service install' resmi Cloudflare):
haspra service install --with-tunnel <nama-atau-uuid-tunnel>

# Restart / cek status / hapus service:
haspra service restart
haspra service status
haspra service uninstall
```

#### Linux VPS (`systemd`)
```bash
# System-wide service (otomatis memakai user SUDO_USER, tidak pernah jalan sebagai root):
sudo haspra service install

# Dengan Cloudflare Named Tunnel sekalian:
sudo haspra service install --with-tunnel <nama-atau-uuid-tunnel>

# Atau rootless (tanpa sudo):
haspra service install --user
```
Akses Dashboard `:5101` di VPS dari laptop lo lewat SSH port-forwarding:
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

- **Graceful shutdown, verifikasi versi, & manifest-tracked swap (Windows):** `haspra service restart`, `haspra update`, dan `scripts/install.ps1` menghentikan daemon Windows secara kooperatif lewat `EventWaitHandle` (`Local\Haspra.Daemon.Shutdown.<hash>`, tanpa `OpenProcess`/`Stop-Process`), menukar bundle multi-file secara atomik berbasis `.haspra-bundle-manifest.json` (menjaga file lain di folder yang sama & anti-junction `ReparsePoint`), lalu memverifikasi versi live melalui `:5101/admin/api/health` (fallback `/admin/api/state`). Exit code mengembalikan `1` bila `--restart` eksplisit gagal atau service terpasang gagal diverifikasi. *(Catatan migrasi: untuk upgrade 1x dari `<= v0.4.8` single-file ke `v0.4.9+` bundle di Windows, jalankan ulang one-liner `install.ps1` — installer otomatis memigrasikan task `HaspraDaemon` lama dari `conhost.exe` ke `haspraw.exe`.)*
- **Keamanan berlapis:** Hanya mengunduh lewat HTTPS dari host GitHub resmi (termasuk validasi setiap redirect), verifikasi SHA-256 constant-time (`FixedTimeEquals`) terhadap `SHA256SUMS.txt`, proteksi Zip-Slip, dan rollback otomatis jika gagal swap di Windows.
- **Alternatif:** Menjalankan ulang one-liner `install.ps1` / `install.sh` juga bersifat idempoten dan otomatis mengganti binary dengan versi terbaru.
- **Cek versi terpasang:** `haspra --version`.

---

## Verifikasi Tunnel Sebelum Connect ke Gemini Web

Ganti `<domain>` dengan domain tunnel lo:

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

> **Catatan Cloudflare:** Jangan pasang **Cloudflare Access (Zero Trust login screen)** di subdomain `haspra.<domain-lo>` karena Gemini Web memanggil `/.well-known/*`, `/oauth/token`, dan `/mcp` secara server-to-server.

---

## Menggunakan Admin Dashboard (`http://127.0.0.1:5101`)

Buka **`http://127.0.0.1:5101`** di browser lokal *(di Edge/Chrome lo juga bisa klik **Install this site as an app** untuk membukanya sebagai jendela aplikasi mandiri)*.

### 1. Aktifkan Desktop Approval Alerts (Agar Tidak Pernah Kena Timeout!)
- Klik tombol **`Alerts: OFF`** di pojok kanan atas header → izinkan notifikasi browser → berubah menjadi **`Alerts: ON`**.
- Setiap kali Gemini Web mengirim request `apply_edits`, `run_checks`, atau `oauth_authorize` baru saat tab `:5101` sedang di belakang layar:
  - Judul tab langsung berubah menjadi **`(1) Pending — Haspra`**.
  - Muncul **Windows/OS Toast Notification** (klik notifikasi langsung memfokuskan browser ke tab **Live Console**).
  - Notifikasi otomatis tertutup begitu request selesai di-approve/reject.

### 2. Kelola Workspace (Tab `Workspaces & Security`)
- Klik **`+ Add Workspace`** (hot-reload tanpa restart Haspra):
  - **Logical Alias:** `^[a-z0-9][a-z0-9-]{1,31}$` (AI hanya melihat alias, bukan path disk).
  - **Policy:** `AskApprove` (read-only otomatis, tulis/CLI lewat approval) atau `ReadOnly`.
  - **Auto-Approve Override:** `FollowGlobal` | `AlwaysAsk` | `Safe`.
  - **Protected Branches:** Default `main, master, production` (mutasi file di branch ini diblokir di Gate 2 — pindah ke branch fitur saat mengedit kode).
- **Konfigurasi Live `SDLC Guardrail Bundle`:** Klik tombol **`Configure`** pada baris `SDLC Guardrail Bundle` di kartu **Gate 2 Hard Security Boundaries** untuk mengganti `SdlcBundlePath` secara langsung (termasuk tombol cepat `Use ~/.gemini`, `Clear (SilentSkip)`, dan `Test Path`). Perubahan langsung aktif (*live apply*) pada `load_sdlc_context` & `sdlc-guardrails.mjs` dan tersimpan atomik ke `config.json` tanpa restart daemon.

### 3. Kontrol Harian (Tab `Live Console`)
- **Shortcut Keyboard Approval (kartu teratas):** `A` (*Approve Once*), `S` (*Approve for Session*, otomatis nonaktif pada OAuth/`DELETE`/file manifest `.csproj`/`package.json`/command tanpa subcommand), `R` (*Reject* + catatan koreksi untuk Gemini Web).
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
| **`git_status_diff`** | Read-Only | `workspace`, `mode` (`status`\|`diff_unstaged`\|`diff_staged`\|`diff_stat`), `path?` | Otomatis `ALLOWED`; read-only git. |
| **`load_sdlc_context`** | Read-Only | `category` (`agent`\|`rule`\|`skill`), `name` | Otomatis `ALLOWED`; baca markdown dari `SdlcBundlePath` (`silent_skip` jika kosong). |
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
| `DEADLINE_EXCEEDED` di Gemini Web | Approval di `:5101` terlalu lama tidak diklik (~60s client timeout Gemini Web). | Aktifkan tombol **`Alerts: ON`** di `:5101` agar muncul Windows Toast Notification, atau gunakan **Approve for Session** / **Auto-Approve: Safe**. |
| `400 VALIDATION_FAILED` (`Host header ...`) | Hostname tunnel belum ada di `allowedHosts`. | Jalankan `haspra setup` ulang atau tambah domain ke `allowedHosts` di `config.json`, lalu restart service. |
| `403 CSRF_INVALID` di `:5101` | Daemon baru restart sehingga CSRF nonce berubah. | Klik tombol **`Reload Page`** pada banner merah. |
| `429 Too Many Requests` (`Retry-After: 60`) | `>10` gagal auth dalam `60s` dari IP sama. | Tunggu 60 detik, cek secret/token, pastikan `trustCloudflareHeaders` sesuai proxy. |
| `PROTECTED_BRANCH` pada `apply_edits` | Repo sedang di branch `main`/`master`/`production`. | Pindah ke branch fitur (`git checkout -b ...`) atau sesuaikan `ProtectedBranches` di Edit Workspace. |
| `GUARDRAIL_BLOCKED` / `PATH_ESCAPE` | Command/path melanggar Gate 2 (`.git`, `.env`, secret files, DB CLI, shell injection). | Gate 2 tidak dapat dimatikan (by design). |
| macOS `SIGKILL` / Gatekeeper block | Binary belum ad-hoc signed / kena quarantine. | Gunakan `scripts/install.sh` (otomatis), atau jalankan `xattr -dr com.apple.quarantine ./haspra && codesign --force --sign - ./haspra`. |
