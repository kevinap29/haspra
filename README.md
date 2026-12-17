# Haspra

**Haspra** (*hasp* + *-ra*) is a self-contained `.NET 10` cross-OS local workspace MCP daemon (`haspra.exe` CLI + `haspraw.exe` background host on Windows, `haspra` single-file binary on Linux/macOS) that connects Cloud AI clients (such as **Gemini Web** via Remote MCP + OAuth 2.1, or CLI/Cursor/Antigravity via Static Bearer PAT) to explicitly allowlisted local repositories under strict local approval and 5-gate security guardrails.

> **Full Step-by-Step Guide (Bahasa Indonesia):** Lihat [docs/Haspra Installation & Usage Guide.md](docs/Haspra%20Installation%20&%20Usage%20Guide.md) untuk panduan 3-langkah instalasi, setup Cloudflare Tunnel, pemakaian Dashboard `:5101` (+ Desktop Alerts), referensi 8 MCP tools, self-update, dan troubleshooting.

---

## Quick Start (3 Commands)

### 1. Install (One-Liner, SHA-256 Verified)

**Windows (PowerShell):**
```powershell
irm https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.ps1 | iex
```

**Linux / macOS:**
```bash
curl -fsSL https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.sh | bash
```
*(No `.NET Runtime` required; automatically verifies `SHA256SUMS.txt`, installs to `PATH`, and runs `xattr` + ad-hoc `codesign` on macOS.)*

<details>
<summary><strong>Private Repository Access (Fine-Grained PAT: <code>Contents: Read-only</code>)</strong></summary>

Each collaborator with **Read** access to `kevinap29/haspra` can install and update using their own Fine-Grained PAT scoped strictly to `kevinap29/haspra` with **`Contents: Read-only`** via environment variables (`HASPRA_GITHUB_TOKEN` → `GITHUB_TOKEN` → `GH_TOKEN`):

**Windows (PowerShell):**
```powershell
$env:GITHUB_TOKEN = "github_pat_..."
irm https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.ps1 -Headers @{ Authorization = "Bearer $env:GITHUB_TOKEN" } | iex
```

**Linux / macOS:**
```bash
export GITHUB_TOKEN="github_pat_..."
printf 'header = "Authorization: Bearer %s"\n' "$GITHUB_TOKEN" | curl -fsSL --proto '=https' --tlsv1.2 -K - https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.sh | bash
```

**Updating later (uses the same env var; `Authorization` is automatically stripped on CDN redirects):**
```bash
haspra update --check
haspra update          # Auto-restarts installed daemon (use --no-restart to skip, or --restart to force even when up to date)
```
</details>

### 2. Interactive Setup Wizard

```bash
haspra setup
```
Configures your public HTTPS domain (`PublicMcpUrl`, `AllowedHosts`), proxy/tunnel mode (auto-detects `~/.cloudflared/<uuid>.json` and generates `~/.cloudflared/config.yml`), optional initial workspace, optional local Antigravity SDLC bundle (auto-detects portable `"~/.gemini"` cross-OS or accepts a custom clone path via `--sdlc-bundle`), and prints your one-time `OAuth Client ID`, `OAuth Client Secret`, and `Static Bearer PAT`.

### 3. Start as Background Service

```bash
# Windows (native WinExe 'haspraw.exe' logon task — zero console window, no conhost.exe, no Admin/UAC required) or macOS (LaunchAgent)
haspra service install

# Optional: also manage Cloudflare Named Tunnel (on Windows, prefer Cloudflare's official 'cloudflared service install' for headless tunnel operation)
haspra service install --with-tunnel <tunnel-name-or-uuid>

# Restart or inspect installed daemon service (Windows / Linux systemd / macOS launchd)
haspra service restart
haspra service status

# Linux VPS (systemd — automatically uses SUDO_USER, never runs daemon as root)
sudo haspra service install
# Or rootless user systemd:
haspra service install --user
```

Then open **`http://127.0.0.1:5101`** locally (or via `ssh -N -L 5101:127.0.0.1:5101 user@vps`), click **`Alerts: OFF` → `Alerts: ON`** to enable native Desktop Approval Notifications, and connect Gemini Web.

---

## Updating to New Releases

Haspra's running daemon stays **100% offline** (zero silent background self-execution). Upgrade explicitly whenever a new GitHub Release is published:

```bash
# Check if a newer release exists (no download)
haspra update --check

# Download, verify SHA-256 against SHA256SUMS.txt, atomically swap binary, and auto-restart installed daemon
haspra update

# Skip automatic service restart, or force restart even when already up to date
haspra update --no-restart
haspra update --restart
```

*(Re-running `install.ps1` or `install.sh` is also idempotent and SHA-256 verified.)*

---

## Features & Architecture

- **Cross-OS Self-Contained Native Packaging:** Non-AOT self-contained `.NET 10` releases (`win-x64` unpacked multi-file bundle `haspra-win-x64-bundle.zip` with PE VersionInfo metadata + `haspra.exe` CLI + `haspraw.exe` WinExe daemon and zero `%TEMP%` self-extraction; `linux-x64`, `osx-arm64`, `osx-x64` single-file `.tar.gz`), all with embedded Admin UI (`EmbeddedResource`) and bundled native SQLite (`e_sqlite3`).
- **Dual-Port Kestrel Isolation:**
  - **`:5100` (Public MCP & OAuth 2.1 via Tunnel/Reverse Proxy):** Explicit route allowlist (`/mcp`, `/healthz`, `/.well-known/oauth-*`, `/oauth/*`), Dual-Auth Bearer (`haspra_at_*` OAuth 2.1 + `haspra_live_*` Static PAT), RFC 9728 `401` discovery header, `AllowedHosts`/`Origin` validation, `2 MiB` body cap, and IP-based auth failure rate-limiting (`429`). Never exposes `/` or `/admin/*`.
  - **`:5101` (Localhost-Only Admin Dashboard & API):** Strict loopback `Host` allowlist (`127.0.0.1:5101`, `localhost:5101`, `[::1]:5101`), zero CORS, `Sec-Fetch-Site` check, per-boot 256-bit `X-Haspra-Csrf` nonce, strict CSP with per-boot `<script nonce>`, Desktop Notification + `(N)` Tab Badge, live `SDLC Guardrail Bundle` configuration modal (persisted atomically to `config.json` with `host_updated` SSE), and zero external CDN dependencies.
- **5 Security Gates:**
  1. **Gate 1:** Dual-Auth Bearer (`FixedTimeEquals`) + Global `Pause All Calls` kill switch.
  2. **Gate 2 (Non-Overridable):** Logical workspace allowlist, canonical path boundary & symlink/Windows-ADS/8.3 guard, `.git/**` lock, Hard Secret Denylist, nested `.gitignore`, protected branch write lock, and fail-closed `sdlc-guardrails.mjs` bridge.
  3. **Gate 3:** Per-workspace policy (`AskApprove` / `ReadOnly`), `AutoApproveOverride` (`FollowGlobal` / `AlwaysAsk` / `Safe`), in-memory Session Rules, and Loop Breaker (`>10` mutations/60s or `3` consecutive failures).
  4. **Gate 4:** Local Approval Queue (`:5101`) with unified diff preview, SHA-256 atomic pre-check, delete warnings, 75s fail-closed countdown (`120s` for OAuth consent), and `10s` MCP progress heartbeats.
  5. **Gate 5:** Atomic TOCTOU-checked writes with rollback, controlled direct-`ArgumentList` subprocess execution (`WindowsJobObject` / POSIX process-tree `Force-Stop`), output redaction, 8.8 KB spill cache, and SQLite WAL audit trail with NDJSON export.

---

## CLI Reference & Default OS Data Directories

| OS | Data Directory (`config.json`, `haspra.db`, `secrets.dat`) | Cache / Spills Directory |
| :--- | :--- | :--- |
| **Windows** | `%LOCALAPPDATA%\Haspra` | `%LOCALAPPDATA%\Haspra\cache` |
| **Linux** | `${XDG_CONFIG_HOME:-~/.config}/haspra` | `${XDG_CACHE_HOME:-~/.cache}/haspra` |
| **macOS** | `~/Library/Application Support/Haspra` | `~/Library/Caches/Haspra` |

Set `HASPRA_DATA_DIR=/custom/path` to override the data directory.

```bash
haspra --version                                        # Print embedded release version
haspra --help                                           # Show CLI subcommands
haspra setup                                            # Interactive config, tunnel, workspace & secret setup
haspra init                                             # Create default config.json & secrets.dat
haspra check-config                                     # Validate config.json, workspaces & SDLC bundle
haspra service install|uninstall|restart|status [--with-tunnel <id>] [--user] [--dry-run]
haspra update [--check] [--version vX.Y.Z] [--restart|--no-restart]  # Explicit SHA-256-verified self-updater (auto-restarts daemon)
haspra token rotate --mode grace_10m|revoke_now         # Rotate Static Bearer PAT
haspra                                                  # Run daemon in foreground (initializes haspra.db)
```

---

## Public HTTPS Exposure (`:5100` Only)

**Never** proxy port `:5101` to the public internet. Forward **only** `http://127.0.0.1:5100` with proxy timeouts `>= 120s`.

### Cloudflare Tunnel (`~/.cloudflared/config.yml`)
*(Generated automatically by `haspra setup` when choosing Cloudflare Named Tunnel.)*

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
    listen 443 ssl http2;
    server_name haspra.example.com;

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

> Set `"trustCloudflareHeaders": false` in `config.json` when using Caddy/Nginx without Cloudflare.

---

## Build from Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/):

```bash
dotnet build Haspra.slnx
dotnet test Haspra.slnx

dotnet publish src/Haspra.Host    -c Release -r win-x64   -o dist/win-x64
dotnet publish src/Haspra.WinHost -c Release -r win-x64   -o dist/win-x64
dotnet publish src/Haspra.Host    -c Release -r linux-x64 -o dist/linux-x64
dotnet publish src/Haspra.Host    -c Release -r osx-arm64 -o dist/osx-arm64
dotnet publish src/Haspra.Host    -c Release -r osx-x64   -o dist/osx-x64
```
