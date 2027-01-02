<p align="center">
  <img src="website/static/favicon.svg" alt="Haspra — Hasp Lock Logo" width="72" height="72" />
</p>

<h1 align="center">Haspra</h1>

<p align="center">
  <strong>Self-Contained <code>.NET 10</code> Local Workspace MCP Daemon.</strong><br/>
  5 Non-Overridable Security Gates · Local Diff Approval · Built-In SDLC Pack · Dual <code>--stdio</code> &amp; OAuth 2.1 Streamable HTTP
</p>

<p align="center">
  <strong>English</strong> · <a href="README.id.md">Bahasa Indonesia</a> · <a href="https://kevinap29.github.io/haspra/">Docs Website</a> · <a href="https://kevinap29.github.io/haspra/changelog/">Changelog</a> · <a href="https://kevinap29.github.io/haspra/demo/">Live Demo</a>
</p>

<p align="center">
  <a href="LICENSE"><img alt="License: Apache-2.0" src="https://img.shields.io/badge/License-Apache_2.0-blue.svg" /></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4.svg" />
  <a href="https://kevinap29.github.io/haspra/"><img alt="Website & Docs" src="https://img.shields.io/badge/Docs-EN%20%7C%20ID-14b8a6" /></a>
  <a href="https://kevinap29.github.io/haspra/demo/"><img alt="Live Demo" src="https://img.shields.io/badge/Live%20Demo-Interactive-0d9488" /></a>
  <a href="https://glama.ai/mcp/servers/kevinap29/haspra"><img alt="Glama MCP Server" src="https://glama.ai/mcp/servers/kevinap29/haspra/badges/score.svg" /></a>
  <a href="https://github.com/sponsors/kevinap29"><img alt="GitHub Sponsors" src="https://img.shields.io/badge/Sponsor-GitHub%20Sponsors-ea4aaa?logo=githubsponsors&logoColor=white" /></a>
  <a href="https://ko-fi.com/kevinap29"><img alt="Ko-fi" src="https://img.shields.io/badge/Ko--fi-Support-FF5E5B?logo=ko-fi&logoColor=white" /></a>
  <a href="https://trakteer.id/kevinap29"><img alt="Trakteer" src="https://img.shields.io/badge/Trakteer-Support%20Indonesia-BE1E2D" /></a>
</p>

<p align="center">
  <a href="https://kevinap29.github.io/haspra/demo/">
    <img src="website/static/og-image.png" alt="Haspra — Local Workspace MCP Daemon & Admin Console" width="760" />
  </a>
</p>

**Haspra** (*hasp* + *-ra*) is a self-contained `.NET 10` cross-OS local workspace MCP daemon (`haspra.exe` CLI + `haspraw.exe` background host on Windows, `haspra` single-file binary on Linux/macOS) that connects Cloud AI clients (such as **Gemini Web** via Remote MCP + OAuth 2.1, or CLI/Cursor/Antigravity via Static Bearer PAT or local `--stdio`) to explicitly allowlisted local repositories under strict local approval and 5-gate security guardrails.

> **Documentation, Glama Directory & Live Demo:** Browse the [Online Docs (EN / ID)](https://kevinap29.github.io/haspra/), inspect the [Glama.ai MCP Server Listing](https://glama.ai/mcp/servers/kevinap29/haspra), or try the [Interactive Dashboard Demo](https://kevinap29.github.io/haspra/demo/) directly in your browser. In-repo step-by-step guides: **[English](docs/en/installation-and-usage.md)** · **[Bahasa Indonesia](docs/id/installation-and-usage.md)**.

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

### 2. Interactive Setup Wizard

```bash
haspra setup
```
Configures your public HTTPS domain (`PublicMcpUrl`, `AllowedHosts`), proxy/tunnel mode (auto-detects `~/.cloudflared/<uuid>.json` and generates `~/.cloudflared/config.yml`), optional initial workspace, SDLC Guardrail Bundle (**fresh installs default to the Built-In Embedded SDLC Pack — zero Node.js, 11 agents / 4 rules / 5 skills + native C# guardrails & `verify_gate`**; configurable via `--sdlc-bundle builtin|none|<path>` for a custom local bundle or `SilentSkip`), and prints your one-time `OAuth Client ID`, `OAuth Client Secret`, and `Static Bearer PAT`.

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
# Optional: diagnose local setup, or opt-in sync built-in SDLC pack to IDE clients (7 targets)
haspra doctor
haspra clients sync --targets detected --dry-run

# Optional: run as a local stdio MCP server (zero open ports, logs strictly to stderr)
haspra --stdio

# Optional: run the official GHCR OCI --stdio container (Official MCP Registry: io.github.kevinap29/haspra)
docker pull ghcr.io/kevinap29/haspra:1.1.6
docker run -i --rm -v haspra-data:/home/haspra/.config/haspra ghcr.io/kevinap29/haspra:1.1.6
```

Then open **`http://127.0.0.1:5101`** locally (or via `ssh -N -L 5101:127.0.0.1:5101 user@vps`), inspect live **Token Savings (30d)** telemetry, click **`Alerts: OFF` → `Alerts: ON`** to enable native Desktop Approval Notifications, connect Gemini Web, and optionally click **`Copy Skill`** on the **Gemini Web OAuth 2.1 Connector** card to install the bundle-agnostic [`haspra-workspace-lead.md`](docs/skills/haspra-workspace-lead.md) skill in Gemini Web.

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
  - **`:5100` (Public MCP & OAuth 2.1 via Tunnel/Reverse Proxy):** Explicit route allowlist (`/mcp`, `/healthz`, `/.well-known/oauth-*`, `/oauth/*`), bundle-agnostic MCP `ServerInstructions` + `load_sdlc_context(category: "catalog")` discovery, Dual-Auth Bearer (`haspra_at_*` OAuth 2.1 + `haspra_live_*` Static PAT), RFC 9728 `401` discovery header, `AllowedHosts`/`Origin` validation, `2 MiB` body cap, and IP-based auth failure rate-limiting (`429`). Never exposes `/` or `/admin/*`.
  - **`:5101` (Localhost-Only Admin Dashboard & API):** Strict loopback `Host` allowlist (`127.0.0.1:5101`, `localhost:5101`, `[::1]:5101`), zero CORS, `Sec-Fetch-Site` check, per-boot 256-bit `X-Haspra-Csrf` nonce, strict CSP with per-boot `<script nonce>`, Desktop Notification + `(N)` Tab Badge, live `SDLC Guardrail Bundle` configuration modal (persisted atomically to `config.json` with `host_updated` SSE), 1-click offline Gemini Web Skill copy/preview (`GET /admin/api/settings/gemini-skill`), and zero external CDN dependencies.
- **5 Security Gates:**
  1. **Gate 1:** Dual-Auth Bearer (`FixedTimeEquals`) + Global `Pause All Calls` kill switch.
  2. **Gate 2 (Non-Overridable):** Logical workspace allowlist, canonical path boundary & symlink/Windows-ADS/8.3 guard, `.git/**` lock, Hard Secret Denylist, nested `.gitignore`, protected branch write lock, and native C# `BuiltInSdlcGuardrailEvaluator` (`haspra guardrail-check`) or custom `sdlc-guardrails.mjs` bridge.
  3. **Gate 3:** Per-workspace policy (`AskApprove` / `ReadOnly`), `AutoApproveOverride` (`AlwaysAsk` hard lock over Session Rules / `Safe` / `FollowGlobal`), TTL-bounded in-memory Session Rules (`60m`, Safe-command parity), Global `Full` mode auto-OFF TTL (`30m`), and Loop Breaker (`>10` mutations/60s or `3` consecutive failures, auto-clearing active Session Rules).
  4. **Gate 4:** Local Approval Queue (`:5101`) with unified diff preview, SHA-256 atomic pre-check, delete warnings, 75s fail-closed countdown (`120s` for OAuth consent), and `10s` MCP progress heartbeats.
  5. **Gate 5:** Atomic TOCTOU-checked writes with rollback, controlled direct-`ArgumentList` subprocess execution (`WindowsJobObject` / POSIX process-tree `Force-Stop`), `OutputRedactor` (`haspra_*`, companion Vaultra `vlt_*`, Bearer & PEM keys), JSON Schema 2020-12 + typed `outputSchema`/`StructuredContent`, 8.8 KB spill cache, and SQLite WAL v2 audit + token-savings telemetry.

> **Google Gemini Web MCP Supervision & Responsible Use:** Haspra uses official **Remote MCP + OAuth 2.1 (`Connected Apps`)** with zero cookie extraction, zero IDE binary patching, and zero account pooling. Use Haspra strictly for single-user interactive sessions under human supervision, and keep untrusted third-party repositories on `OFF`/`Safe` mode with `AlwaysAsk` or `ReadOnly` workspace isolation.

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

> Set `"trustCloudflareHeaders": false` in `config.json` when using Caddy/Nginx without Cloudflare.

---

## Build from Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/) and [Node.js 22+](https://nodejs.org/) (to compile the embedded Svelte 5 Admin UI in `admin-ui/` into `src/Haspra.Host/wwwroot/`):

```bash
# 1. Build embedded Admin UI (required on a fresh clone; otherwise HASPRA001)
cd admin-ui && npm ci && npm run build && cd ..

# 2. Build, test, and publish .NET binaries
dotnet build Haspra.slnx
dotnet test Haspra.slnx

dotnet publish src/Haspra.Host    -c Release -r win-x64   -o dist/win-x64
dotnet publish src/Haspra.WinHost -c Release -r win-x64   -o dist/win-x64
dotnet publish src/Haspra.Host    -c Release -r linux-x64 -o dist/linux-x64
dotnet publish src/Haspra.Host    -c Release -r osx-arm64 -o dist/osx-arm64
dotnet publish src/Haspra.Host    -c Release -r osx-x64   -o dist/osx-x64
```

---

## Support

**Companion MCP Server:** Pair Haspra with [**Vaultra MCP**](https://github.com/kevinap29/vaultra) ([Docs](https://kevinap29.github.io/vaultra/)) for persistent cross-session architectural memory (SQLite Hybrid FTS5+Vector, Qdrant, or Obsidian) auto-detected by Haspra's Built-In SDLC Pack.

Haspra is free and open-source under the Apache License 2.0. If Haspra saves you time or helps keep your local AI workflows secure, consider supporting ongoing development — donations help fund **Windows Code Signing**, **Apple Developer Notarization**, and continued maintenance across my open-source projects:

- **GitHub Sponsors (Monthly / One-Time):** [Sponsor @kevinap29 on GitHub](https://github.com/sponsors/kevinap29)
- **Global (PayPal / Cards):** [Support on Ko-fi](https://ko-fi.com/kevinap29)
- **Indonesia (QRIS / GoPay / OVO / DANA):** [Traktir Kopi di Trakteer](https://trakteer.id/kevinap29)

---

## License

Licensed under the [Apache License 2.0](LICENSE).
