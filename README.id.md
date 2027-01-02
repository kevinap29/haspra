<p align="center">
  <img src="website/static/favicon.svg" alt="Haspra — Logo Kunci Hasp" width="72" height="72" />
</p>

<h1 align="center">Haspra</h1>

<p align="center">
  <strong>Daemon MCP Workspace Lokal Self-Contained Berbasis <code>.NET 10</code>.</strong><br/>
  5 Gerbang Keamanan Non-Overridable · Approval Diff Lokal · Built-In SDLC Pack · Dual <code>--stdio</code> &amp; OAuth 2.1 Streamable HTTP
</p>

<p align="center">
  <a href="README.md">English</a> · <strong>Bahasa Indonesia</strong> · <a href="https://kevinap29.github.io/haspra/id/docs/quick-start/">Website Docs</a> · <a href="https://kevinap29.github.io/haspra/changelog/">Changelog</a> · <a href="https://kevinap29.github.io/haspra/demo/">Demo Interaktif</a>
</p>

<p align="center">
  <a href="LICENSE"><img alt="License: Apache-2.0" src="https://img.shields.io/badge/License-Apache_2.0-blue.svg" /></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4.svg" />
  <a href="https://kevinap29.github.io/haspra/id/docs/quick-start/"><img alt="Website & Docs" src="https://img.shields.io/badge/Docs-EN%20%7C%20ID-14b8a6" /></a>
  <a href="https://kevinap29.github.io/haspra/demo/"><img alt="Live Demo" src="https://img.shields.io/badge/Live%20Demo-Interaktif-0d9488" /></a>
  <a href="https://glama.ai/mcp/servers/kevinap29/haspra"><img alt="Glama MCP Server" src="https://glama.ai/mcp/servers/kevinap29/haspra/badges/score.svg" /></a>
  <a href="https://github.com/sponsors/kevinap29"><img alt="GitHub Sponsors" src="https://img.shields.io/badge/Sponsor-GitHub%20Sponsors-ea4aaa?logo=githubsponsors&logoColor=white" /></a>
  <a href="https://ko-fi.com/kevinap29"><img alt="Ko-fi" src="https://img.shields.io/badge/Ko--fi-Support-FF5E5B?logo=ko-fi&logoColor=white" /></a>
  <a href="https://trakteer.id/kevinap29"><img alt="Trakteer" src="https://img.shields.io/badge/Trakteer-Support%20Indonesia-BE1E2D" /></a>
</p>

<p align="center">
  <a href="https://kevinap29.github.io/haspra/demo/">
    <img src="website/static/og-image.png" alt="Haspra — Daemon MCP Workspace Lokal & Konsol Admin" width="760" />
  </a>
</p>

**Haspra** (*hasp* + *-ra*) adalah daemon MCP workspace lokal self-contained berbasis `.NET 10` lintas-OS (`haspra.exe` CLI + `haspraw.exe` background host di Windows, binary single-file `haspra` di Linux/macOS) yang menghubungkan klien Cloud AI (seperti **Gemini Web** lewat Remote MCP + OAuth 2.1, atau CLI/Cursor/Antigravity lewat Static Bearer PAT maupun `--stdio` lokal) ke repositori lokal yang secara eksplisit di-allowlist di bawah persetujuan lokal ketat dan 5 gerbang keamanan (*5-gate security guardrails*).

> **Dokumentasi, Direktori Glama & Demo Langsung:** Buka [Portal Dokumentasi Online (ID / EN)](https://kevinap29.github.io/haspra/id/docs/quick-start/), lihat [Listing MCP Server di Glama.ai](https://glama.ai/mcp/servers/kevinap29/haspra), atau coba [Demo Dashboard Interaktif](https://kevinap29.github.io/haspra/demo/) langsung di browser. Panduan langkah-demi-langkah di repo: **[Bahasa Indonesia](docs/id/installation-and-usage.md)** · **[English](docs/en/installation-and-usage.md)**.

---

## Quick Start (3 Perintah)

### 1. Install (One-Liner, Terverifikasi SHA-256)

**Windows (PowerShell):**
```powershell
irm https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.ps1 | iex
```

**Linux / macOS:**
```bash
curl -fsSL https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.sh | bash
```
*(Tidak butuh `.NET Runtime`; otomatis memverifikasi `SHA256SUMS.txt`, memasang ke `PATH`, serta menjalankan `xattr` + ad-hoc `codesign` di macOS.)*

### 2. Wizard Konfigurasi Interaktif

```bash
haspra setup
```
Mengatur domain HTTPS publik (`PublicMcpUrl`, `AllowedHosts`), mode proxy/tunnel (mendeteksi `~/.cloudflared/<uuid>.json` otomatis & membuat `~/.cloudflared/config.yml`), workspace awal opsional, **SDLC Guardrail Bundle** lokal opsional (mendukung repo pendamping [antigravity-custom-agents](https://github.com/kevinap29/antigravity-custom-agents) lewat deteksi otomatis `"~/.gemini"`, folder/clone custom lewat `--sdlc-bundle`, atau mode `SilentSkip`), serta mencetak sekali tampil `OAuth Client ID`, `OAuth Client Secret`, dan `Static Bearer PAT`.

### 3. Jalankan Sebagai Layanan Latar Belakang

```bash
# Windows (WinExe native 'haspraw.exe' logon task — tanpa jendela konsol, tanpa conhost.exe, tanpa Admin/UAC) atau macOS (LaunchAgent)
haspra service install

# Opsional: kelola juga Cloudflare Named Tunnel (di Windows disarankan memakai 'cloudflared service install' resmi Cloudflare)
haspra service install --with-tunnel <tunnel-name-or-uuid>

# Restart atau cek status daemon service (Windows / Linux systemd / macOS launchd)
haspra service restart
haspra service status

# Linux VPS (systemd — otomatis memakai SUDO_USER, tidak pernah menjalankan daemon sebagai root)
sudo haspra service install
# Atau rootless user systemd:
haspra service install --user
# Opsional: diagnostik lokal, atau sinkronisasi opt-in paket SDLC tertanam ke klien IDE (7 target)
haspra doctor
haspra clients sync --targets detected --dry-run

# Opsional: jalankan sebagai server MCP stdio lokal (tanpa port terbuka, log ketat ke stderr)
haspra --stdio

# Opsional: jalankan container OCI --stdio resmi dari GHCR (Official MCP Registry: io.github.kevinap29/haspra)
docker pull ghcr.io/kevinap29/haspra:1.1.5
docker run -i --rm -v haspra-data:/home/haspra/.config/haspra ghcr.io/kevinap29/haspra:1.1.5
```

Lalu buka **`http://127.0.0.1:5101`** secara lokal (atau lewat `ssh -N -L 5101:127.0.0.1:5101 user@vps`), pantau telemetri **Token Savings (30d)** secara live, klik **`Alerts: OFF` → `Alerts: ON`** untuk mengaktifkan notifikasi desktop approval, hubungkan klien MCP Anda, dan opsional klik **`Copy Skill`** di kartu **Gemini Web OAuth 2.1 Connector** untuk memasang skill bundle-agnostic [`haspra-workspace-lead.md`](docs/skills/haspra-workspace-lead.md) di Gemini Web.

---

## Update ke Rilis Baru (`haspra update`)

Daemon Haspra yang sedang berjalan tetap **100% offline** (tidak pernah diam-diam mengunduh/mengeksekusi binary di background). Upgrade secara eksplisit kapan pun rilis baru terbit di GitHub Releases:

```bash
# Cek apakah ada rilis lebih baru (tanpa download)
haspra update --check

# Download, verifikasi SHA-256 terhadap SHA256SUMS.txt, tukar binary secara atomik, & restart daemon otomatis
haspra update

# Lewati restart otomatis, atau paksa restart meski sudah up to date
haspra update --no-restart
haspra update --restart
```

*(Menjalankan ulang `install.ps1` atau `install.sh` juga idempoten dan terverifikasi SHA-256.)*

---

## Fitur & Arsitektur

- **Packaging Native Self-Contained Lintas-OS:** Rilis `.NET 10` non-AOT self-contained (`win-x64` unpacked multi-file bundle `haspra-win-x64-bundle.zip` dengan PE VersionInfo metadata + `haspra.exe` CLI + `haspraw.exe` WinExe daemon tanpa ekstraksi `%TEMP%`; `linux-x64`, `osx-arm64`, `osx-x64` single-file `.tar.gz`), seluruhnya sudah membawa Embedded Admin UI (`EmbeddedResource`) dan native SQLite (`e_sqlite3`).
- **Isolasi Dual-Port Kestrel:**
  - **`:5100` (MCP Publik & OAuth 2.1 via Tunnel/Reverse Proxy):** Allowlist rute eksplisit (`/mcp`, `/healthz`, `/.well-known/oauth-*`, `/oauth/*`), `ServerInstructions` MCP yang bundle-agnostic + discovery `load_sdlc_context(category: "catalog")`, Dual-Auth Bearer (`haspra_at_*` OAuth 2.1 + `haspra_live_*` Static PAT), header discovery RFC 9728 `401`, validasi `AllowedHosts`/`Origin`, batas body `2 MiB`, dan rate-limit kegagalan auth per IP (`429`). Tidak pernah mengekspos `/` atau `/admin/*`.
  - **`:5101` (Admin Dashboard & API Localhost-Only):** Allowlist `Host` loopback ketat (`127.0.0.1:5101`, `localhost:5101`, `[::1]:5101`), nol CORS, cek `Sec-Fetch-Site`, nonce `X-Haspra-Csrf` 256-bit per-boot, strict CSP dengan `<script nonce>` per-boot, Desktop Notification + badge tab `(N)`, modal konfigurasi live `SDLC Guardrail Bundle` (tersimpan atomik ke `config.json` + SSE `host_updated`), salin/pratinjau 1-klik template Gemini Web Skill offline (`GET /admin/api/settings/gemini-skill`), dan nol dependensi CDN eksternal.
- **5 Gerbang Keamanan (*5 Security Gates*):**
  1. **Gate 1:** Dual-Auth Bearer (`FixedTimeEquals`) + saklar darurat global `Pause All Calls`.
  2. **Gate 2 (Mutlak / Non-Overridable):** Allowlist workspace logis, batas path kanonik + guard symlink/Windows-ADS/8.3, kunci `.git/**`, Hard Secret Denylist, nested `.gitignore`, kunci tulis protected branch, dan `BuiltInSdlcGuardrailEvaluator` C# native (`haspra guardrail-check`) atau bridge `sdlc-guardrails.mjs` kustom.
  3. **Gate 3:** Policy per workspace (`AskApprove` / `ReadOnly`), `AutoApproveOverride` (kunci mutlak `AlwaysAsk` atas Session Rules / `Safe` / `FollowGlobal`), Session Rules di memori ber-TTL (`60m`, paritas allowlist Safe), auto-OFF TTL mode Global `Full` (`30m`), dan Loop Breaker (`>10` mutasi/60s atau `3` gagal beruntun yang otomatis membersihkan Session Rules aktif).
  4. **Gate 4:** Antrean Approval Lokal (`:5101`) dengan preview unified diff, pra-cek SHA-256 atomik, peringatan delete, countdown fail-closed 75s (`120s` untuk OAuth consent), dan heartbeat progress MCP tiap `10s`.
  5. **Gate 5:** Penulisan atomik bercek TOCTOU + rollback, eksekusi subproses direct-`ArgumentList` (`WindowsJobObject` / POSIX process-tree `Force-Stop`), `OutputRedactor` (`haspra_*`, token pendamping Vaultra `vlt_*`, Bearer & PEM key), JSON Schema 2020-12 + `outputSchema`/`StructuredContent` bertipe, spill cache 8.8 KB, serta audit trail SQLite WAL v2 + telemetri penghematan token.

> **Supervisi MCP Google Gemini Web & Penggunaan Bertanggung Jawab:** Haspra memakai protokol resmi **Remote MCP + OAuth 2.1 (`Connected Apps`)** tanpa ekstraksi cookie, tanpa binary patching IDE, dan tanpa *account pooling*. Gunakan Haspra khusus untuk sesi interaktif pengguna tunggal di bawah pengawasan manusia, serta tempatkan repositori pihak ketiga pada mode `OFF`/`Safe` dengan isolasi workspace `AlwaysAsk` atau `ReadOnly`.

---

## Referensi CLI & Direktori Data OS

| OS | Direktori Data (`config.json`, `haspra.db`, `secrets.dat`) | Direktori Cache / Spills |
| :--- | :--- | :--- |
| **Windows** | `%LOCALAPPDATA%\Haspra` | `%LOCALAPPDATA%\Haspra\cache` |
| **Linux** | `${XDG_CONFIG_HOME:-~/.config}/haspra` | `${XDG_CACHE_HOME:-~/.cache}/haspra` |
| **macOS** | `~/Library/Application Support/Haspra` | `~/Library/Caches/Haspra` |

Set env var `HASPRA_DATA_DIR=/custom/path` untuk mengubah direktori data.

```bash
haspra --version                                        # Cetak versi rilis tertanam
haspra --help                                           # Tampilkan daftar subcommand CLI
haspra setup                                            # Wizard interaktif config, tunnel, workspace & secret
haspra init                                             # Buat config.json & secrets.dat awal
haspra check-config                                     # Validasi config.json, workspace & SDLC bundle
haspra service install|uninstall|restart|status [--with-tunnel <id>] [--user] [--dry-run]
haspra update [--check] [--version vX.Y.Z] [--restart|--no-restart]  # Self-updater eksplisit terverifikasi SHA-256
haspra token rotate --mode grace_10m|revoke_now         # Rotasi Static Bearer PAT
haspra                                                  # Jalankan daemon di foreground (inisialisasi haspra.db)
```

---

## Eksposur HTTPS Publik (Hanya `:5100`)

**Jangan pernah** mem-proxy port `:5101` ke internet publik. Teruskan **hanya** `http://127.0.0.1:5100` dengan timeout proxy `>= 120s`.

### Cloudflare Tunnel (`~/.cloudflared/config.yml`)
*(Dibuat otomatis oleh `haspra setup` saat memilih Cloudflare Named Tunnel.)*

```yaml
tunnel: <tunnel-uuid>
credentials-file: '/path/to/<tunnel-uuid>.json'

ingress:
  - hostname: haspra.example.com
    service: http://127.0.0.1:5100
    originRequest:
      keepAliveTimeout: 120s
      connectTimeout: 15s
  - service: http_status:404
```

### Caddy
```caddyfile
haspra.example.com {
    reverse_proxy 127.0.0.1:5100 {
        flush_interval -1
        transport http {
            read_timeout 180s
            write_timeout 180s
        }
    }
}
```

### Nginx
```nginx
server {
    listen 443 ssl;
    http2 on;
    server_name haspra.example.com;

    # ssl_certificate     /etc/letsencrypt/live/haspra.example.com/fullchain.pem;
    # ssl_certificate_key /etc/letsencrypt/live/haspra.example.com/privkey.pem;

    client_max_body_size 2m;

    location / {
        proxy_pass http://127.0.0.1:5100;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header Connection "";
        proxy_buffering off;
        proxy_read_timeout 180s;
        proxy_send_timeout 180s;
    }
}
```

> Set `"trustCloudflareHeaders": false` di `config.json` saat memakai Caddy/Nginx tanpa Cloudflare.

---

## Build dari Source

Membutuhkan [.NET 10 SDK](https://dotnet.microsoft.com/) dan [Node.js 22+](https://nodejs.org/) (untuk mengompilasi Embedded Admin UI berbasis Svelte 5 di `admin-ui/` ke `src/Haspra.Host/wwwroot/`):

```bash
# 1. Build Embedded Admin UI (wajib pada fresh clone; jika dilewati, MSBuild gagal cepat HASPRA001)
cd admin-ui && npm ci && npm run build && cd ..

# 2. Build, test, dan publish binary .NET
dotnet build Haspra.slnx
dotnet test Haspra.slnx

dotnet publish src/Haspra.Host    -c Release -r win-x64   -o dist/win-x64
dotnet publish src/Haspra.WinHost -c Release -r win-x64   -o dist/win-x64
dotnet publish src/Haspra.Host    -c Release -r linux-x64 -o dist/linux-x64
dotnet publish src/Haspra.Host    -c Release -r osx-arm64 -o dist/osx-arm64
dotnet publish src/Haspra.Host    -c Release -r osx-x64   -o dist/osx-x64
```

---

## Dukungan / Support

**MCP Server Pendamping:** Pasangkan Haspra dengan [**Vaultra MCP**](https://github.com/kevinap29/vaultra) ([Dokumentasi](https://kevinap29.github.io/vaultra/)) untuk memori arsitektur persisten lintas sesi (SQLite Hybrid FTS5+Vector, Qdrant, atau Obsidian) yang otomatis terdeteksi oleh Built-In SDLC Pack Haspra.

Haspra 100% gratis dan open-source di bawah Lisensi Apache 2.0. Jika Haspra membantu workflow pengembangan Anda, dukungan Anda akan membantu biaya **Windows Code Signing**, **Apple Developer Notarization**, dan pemeliharaan proyek-proyek open-source saya:

- **GitHub Sponsors (Bulanan / Sekali):** [Sponsor @kevinap29 di GitHub](https://github.com/sponsors/kevinap29)
- **Global (PayPal / Kartu):** [Dukung di Ko-fi](https://ko-fi.com/kevinap29)
- **Indonesia (QRIS / GoPay / OVO / DANA):** [Traktir Kopi di Trakteer](https://trakteer.id/kevinap29)

---

## Lisensi

Dirilis di bawah [Apache License 2.0](LICENSE).
