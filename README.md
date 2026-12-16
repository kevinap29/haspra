# Haspra

**Haspra** (*hasp* + *-ra*) is a self-contained `.NET 10` cross-OS local workspace MCP daemon (`haspra.exe` on Windows, `haspra` on Linux/macOS) that connects Cloud AI clients (such as **Gemini Web** via Remote MCP + OAuth 2.1, or CLI/Cursor/Antigravity via Static Bearer PAT) to explicitly allowlisted local repositories under strict local approval and 5-gate security guardrails.

---

## Features & Architecture

- **Single-File Cross-OS Native Binary:** Non-AOT self-contained binary (`win-x64`, `linux-x64`, `osx-arm64`, `osx-x64`) with embedded Admin UI (`EmbeddedResource`) and bundled native SQLite (`e_sqlite3`).
- **Dual-Port Kestrel Isolation:**
  - **`:5100` (Public MCP & OAuth 2.1 via Tunnel/Reverse Proxy):** Explicit route allowlist (`/mcp`, `/healthz`, `/.well-known/oauth-*`, `/oauth/*`), Dual-Auth Bearer (`haspra_at_*` OAuth 2.1 + `haspra_live_*` Static PAT), RFC 9728 `401` discovery header, `AllowedHosts`/`Origin` validation, `2 MiB` body cap, and IP-based auth failure rate-limiting (`429`). Never exposes `/` or `/admin/*`.
  - **`:5101` (Localhost-Only Admin Dashboard & API):** Strict loopback `Host` allowlist (`127.0.0.1:5101`, `localhost:5101`, `[::1]:5101`), zero CORS, `Sec-Fetch-Site` check, per-boot 256-bit `X-Haspra-Csrf` nonce, strict CSP with per-boot `<script nonce>`, and zero external CDN dependencies.
- **5 Security Gates:**
  1. **Gate 1:** Dual-Auth Bearer (`FixedTimeEquals`) + Global `Pause All Calls` kill switch.
  2. **Gate 2 (Non-Overridable):** Logical workspace allowlist, canonical path boundary & symlink/Windows-ADS/8.3 guard, `.git/**` lock, Hard Secret Denylist, nested `.gitignore`, protected branch write lock, and fail-closed `sdlc-guardrails.mjs` bridge.
  3. **Gate 3:** Per-workspace policy (`AskApprove` / `ReadOnly`), `AutoApproveOverride` (`FollowGlobal` / `AlwaysAsk` / `Safe`), in-memory Session Rules, and Loop Breaker (`>10` mutations/60s or `3` consecutive failures).
  4. **Gate 4:** Local Approval Queue (`:5101`) with unified diff preview, SHA-256 atomic pre-check, delete warnings, 75s fail-closed countdown (`120s` for OAuth consent), and `10s` MCP progress heartbeats.
  5. **Gate 5:** Atomic TOCTOU-checked writes with rollback, controlled direct-`ArgumentList` subprocess execution (`WindowsJobObject` / POSIX process-tree `Force-Stop`), output redaction, 8.8 KB spill cache, and SQLite WAL audit trail with NDJSON export.

---

## 1. Build & Publish Single-File Binary

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/) to build from source (published binaries are fully self-contained and require **no** .NET runtime on the target machine).

```bash
# Build & run full test suite
dotnet build Haspra.slnx
dotnet test Haspra.slnx

# Publish self-contained single-file binaries
dotnet publish src/Haspra.Host -c Release -r win-x64   -o dist/win-x64    # -> haspra.exe
dotnet publish src/Haspra.Host -c Release -r linux-x64 -o dist/linux-x64  # -> haspra
dotnet publish src/Haspra.Host -c Release -r osx-arm64 -o dist/osx-arm64  # -> haspra
dotnet publish src/Haspra.Host -c Release -r osx-x64   -o dist/osx-x64    # -> haspra
```

> Copy only the single executable (`haspra.exe` or `haspra`) into any directory — no `wwwroot/` folder or external runtime files are needed.

---

## 2. First-Run Bootstrap & CLI Commands

### Default OS Data Directories

| OS | Data Directory (`config.json`, `haspra.db`, `secrets.dat`) | Cache / Spills Directory |
| :--- | :--- | :--- |
| **Windows** | `%LOCALAPPDATA%\Haspra` | `%LOCALAPPDATA%\Haspra\cache` |
| **Linux** | `${XDG_CONFIG_HOME:-~/.config}/haspra` | `${XDG_CACHE_HOME:-~/.cache}/haspra` |
| **macOS** | `~/Library/Application Support/Haspra` | `~/Library/Caches/Haspra` |

Set `HASPRA_DATA_DIR=/custom/path` to override the data directory (spills are stored under `<HASPRA_DATA_DIR>/cache/spills`).

### CLI Subcommands

```bash
# 1. Initialize config.json and generate one-time credentials (secrets.dat)
haspra init

# 2. Validate config.json, registered workspace root paths, and optional SDLC guardrail bundle
haspra check-config

# 3. Rotate the Static Bearer PAT (10-minute grace window or immediate revoke)
haspra token rotate --mode grace_10m
haspra token rotate --mode revoke_now

# 4. Run the daemon (initializes SQLite haspra.db in WAL mode; binds 127.0.0.1:5100 MCP & 127.0.0.1:5101 Admin UI)
haspra
```

Save the one-time credentials printed by `haspra init` (`OAuth Client ID`, `OAuth Client Secret`, and `Static Bearer PAT`) — only SHA-256 fingerprints are stored in `secrets.dat` (encrypted with DPAPI on Windows or `0600` file permissions on Linux/macOS).

### Example `config.json`

Edit `<DataDir>/config.json` before exposing `:5100` behind your HTTPS tunnel:

```json
{
  "McpPort": 5100,
  "AdminPort": 5101,
  "PublicMcpUrl": "https://haspra.example.com/mcp",
  "AllowedHosts": ["127.0.0.1", "localhost", "haspra.example.com"],
  "AllowedOrigins": [],
  "AllowedAdminHosts": ["127.0.0.1:5101", "localhost:5101", "[::1]:5101"],
  "TrustCloudflareHeaders": true,
  "SdlcBundlePath": null,
  "ApprovalTimeoutSeconds": 75,
  "MaxPendingApprovals": 20,
  "MaxRequestBodyBytes": 2097152,
  "OAuth": {
    "AccessTokenTtlHours": 24,
    "RefreshTokenTtlDays": 30,
    "AuthorizeTimeoutSeconds": 120,
    "MaxPendingOAuthApprovals": 3,
    "AllowedRedirectUriPatterns": [
      "https://*.google.com/*",
      "https://*.googleusercontent.com/*",
      "http://127.0.0.1:*/*",
      "http://localhost:*/*"
    ]
  }
}
```

Then open **`http://127.0.0.1:5101`** locally and add your project workspaces under **Workspaces & Security → + Add Workspace** (hot-reloaded without restarting Haspra).

---

## 3. Public HTTPS Exposure (`:5100` Only)

**Never** proxy port `:5101` to the public internet. Forward **only** `http://127.0.0.1:5100` and configure proxy read/keepalive timeouts `>= 120s` so Gate 4 approval waits (`75s`) do not drop prematurely.

### Option A: Cloudflare Tunnel (`cloudflared`)

`~/.cloudflared/config.yml`:

```yaml
tunnel: <tunnel-uuid>
credentials-file: /etc/cloudflared/<tunnel-uuid>.json

ingress:
  - hostname: haspra.example.com
    service: http://127.0.0.1:5100
    originRequest:
      keepAliveTimeout: 120s
      connectTimeout: 15s
  - service: http_status:404
```

Keep `"TrustCloudflareHeaders": true` in `config.json` so `CF-Connecting-IP` is used for `401` rate-limiting.

### Option B: Caddy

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

### Option C: Nginx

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

> If you are **not** behind Cloudflare, set `"TrustCloudflareHeaders": false` in `config.json`.

### Tunnel Sanity Check

```bash
curl -i https://haspra.example.com/healthz
# -> 200 OK {"status":"ok"}

curl -i https://haspra.example.com/admin/api/state
# -> 404 Not Found (dual-port isolation verified)

curl -i https://haspra.example.com/
# -> 404 Not Found (Admin UI never exposed on :5100)

curl -i https://haspra.example.com/.well-known/oauth-protected-resource
curl -i https://haspra.example.com/.well-known/oauth-authorization-server
# -> 200 OK (valid RFC 9728 / RFC 8414 JSON)
```

---

## 4. Linux VPS Deployment (`systemd` + SSH Tunnel for `:5101`)

Install the `linux-x64` binary to `/usr/local/bin/haspra` (`chmod 755 /usr/local/bin/haspra`) and create `/etc/systemd/system/haspra.service`:

```ini
[Unit]
Description=Haspra Local Workspace MCP Daemon
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
User=haspra
Group=haspra
ExecStart=/usr/local/bin/haspra
Restart=on-failure
RestartSec=3
Environment=DOTNET_EnableWriteXorExecute=0
UMask=0077
NoNewPrivileges=true
PrivateTmp=true

[Install]
WantedBy=multi-user.target
```

Enable and start the service:

```bash
sudo systemctl daemon-reload
sudo systemctl enable --now haspra
sudo journalctl -u haspra -f
```

Access the localhost-only Admin Dashboard (`:5101`) from your workstation over SSH port forwarding (or Tailscale loopback):

```bash
ssh -N -L 5101:127.0.0.1:5101 user@your-vps
```

Then open **`http://127.0.0.1:5101`** in your local browser.

---

## 5. Connecting Gemini Web (OAuth 2.1 + PKCE)

1. Start Haspra and open **`http://127.0.0.1:5101`** (Tab **Workspaces & Security** → **Gemini Web OAuth 2.1 Connector**).
2. Copy the 3 values (or click **Rotate Client Secret (10m Grace)** if you need a fresh secret):
   - **MCP Server URL:** `https://haspra.example.com/mcp`
   - **Client ID:** `haspra_client_...`
   - **Client secret:** `haspra_secret_...`
3. In Gemini Web, open **Connect to an MCP server**, paste the 3 values, and click **Next**.
4. Your browser opens Haspra's OAuth waiting screen while an **`oauth_authorize`** approval card appears in **Pending Approvals** at `http://127.0.0.1:5101` *(never auto-approved, even in Full Auto-Approve mode)*.
5. Verify the `Client ID`, `Redirect Host`, `PKCE: S256`, and `Source IP`, then click **`Approve Connection`**.
6. Gemini Web receives the authorization code, exchanges it for rotating OAuth tokens (`Access 24h · Refresh 30d`), and shows **Connected**.

### Alternative: Static Bearer PAT (CLI / Cursor / Antigravity / `curl`)

```bash
curl -sS https://haspra.example.com/mcp \
  -H "Authorization: Bearer haspra_live_<your-token>" \
  -H "Content-Type: application/json" \
  -H "Accept: application/json, text/event-stream" \
  -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'
```

---

## 6. macOS Troubleshooting (`codesign` & Gatekeeper `xattr`)

Unsigned or downloaded single-file `.NET` binaries on macOS (`osx-arm64` / `osx-x64`) may be blocked by Gatekeeper or killed with `SIGKILL` (`Code Signature Invalid`) on Apple Silicon. Run:

```bash
# 1. Remove the quarantine attribute after downloading/copying the binary
xattr -dr com.apple.quarantine ./haspra

# 2. Ensure executable permission
chmod +x ./haspra

# 3. Apply an ad-hoc code signature (required on Apple Silicon if not notarized)
codesign --force --sign - ./haspra

# 4. Verify signature & initialize
codesign --verify --verbose ./haspra
./haspra init
```

If Haspra runs from a symlinked path like `/var/...` or `/tmp/...`, note that macOS maps them to `/private/var/...` and `/private/tmp/...`; Haspra resolves real canonical paths automatically at Gate 2.

---

## 7. Security & Operational Notes

- **After daemon restart:** Existing browser tabs open on `:5101` will receive `403 CSRF_INVALID` on mutations because the `X-Haspra-Csrf` nonce rotates per boot. Click the persistent **Reload Page** banner to sync the new session.
- **Revoking access instantly:** Click **Pause All Calls** in `:5101` to block all MCP tools (including read-only) immediately, or use **Revoke OAuth Sessions** / **Immediate Revoke & Rotate** under **Workspaces & Security**.
- **Audit trail:** Every MCP tool call and auth failure is logged to SQLite (`haspra.db`, auto-pruned by age/row cap) and can be downloaded as NDJSON via **Export JSONL** (`GET /admin/api/audit/export`).
