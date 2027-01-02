# Haspra MCP — Installation & Usage Guide

**English** · [Bahasa Indonesia](../id/installation-and-usage.md) · [Online Docs Portal](https://kevinap29.github.io/haspra/en/docs/quick-start/) · [Live Demo](https://kevinap29.github.io/haspra/demo/)

A concise 3-step guide to install, run automatically in the background, update, and connect **Haspra** to **Gemini Web (OAuth 2.1)** or other MCP clients (**Static PAT**) on **Windows**, **Linux VPS**, and **macOS**.

---

## Architecture Overview (Dual-Port)

```mermaid
flowchart LR
    GW["Gemini Web / MCP Client"] -->|"HTTPS (OAuth 2.1 / Static PAT)"| T["Cloudflare Tunnel / Caddy / Nginx"]
    T -->|"HTTP :5100 ONLY"| MCP["Haspra MCP + OAuth 2.1 (127.0.0.1:5100)"]
    MCP -->|"Gate 1-5 + SQLite WAL"| WS["Allowlisted Local Workspaces"]
    USER["Local Browser / SSH Tunnel"] -->|"Localhost ONLY (CSRF + Strict CSP)"| UI["Haspra Admin Dashboard (127.0.0.1:5101)"]
    UI <-->|"REST + SSE Live Stream"| MCP
```

- **Port `:5100` (Public via HTTPS Tunnel / Reverse Proxy):** Exposes only `/mcp`, `/healthz`, `/.well-known/oauth-*`, and `/oauth/*`. Every other route including `/` and `/admin/*` always returns **`404`**.
- **Port `:5101` (Localhost-Only):** Embedded Admin Dashboard UI, REST API, and SSE Live Stream. **Never** expose port `:5101` to the public internet.

---

## Quick Start: 3 Commands

### Step 1 — Install Binary (One-Liner, SHA-256 Verified)

Haspra releases are **self-contained** (no `.NET Runtime` needed, no loose `wwwroot/` folder, native SQLite `e_sqlite3` bundled): **Windows (`win-x64`)** ships as an unpacked multi-file directory bundle `haspra-win-x64-bundle.zip` (`haspra.exe` CLI + native WinExe `haspraw.exe` daemon + runtime DLLs with zero `%TEMP%` self-extraction), while **Linux & macOS** ship as single-file `.tar.gz` binaries. The installer downloads the latest GitHub Release, verifies `SHA256SUMS.txt`, and adds `haspra` to `PATH`.

#### Windows (PowerShell)
```powershell
irm https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.ps1 | iex
```
*(Installs to `%LOCALAPPDATA%\Haspra\bin\` — containing `haspra.exe`, `haspraw.exe`, `e_sqlite3.dll`, and runtime DLLs — and adds it to your User `PATH`.)*

#### Linux / macOS
```bash
curl -fsSL https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.sh | bash
```
*(Installs to `~/.local/bin/haspra` or `/usr/local/bin/haspra` when run as root; on macOS automatically runs `xattr -dr com.apple.quarantine` and ad-hoc `codesign --force --sign -`.)*

> **Install a specific version or custom directory:** Set `HASPRA_VERSION=v1.0.0` or `HASPRA_INSTALL_DIR=...` before running the installer, or download manually from [GitHub Releases](https://github.com/kevinap29/haspra/releases).

---

### Step 2 — Interactive Setup Wizard (`haspra setup`)

No need to hand-edit `config.json` or `~/.cloudflared/config.yml`. Just run:

```bash
haspra setup
```

The wizard guides you through:
1. **Public HTTPS domain** (e.g. `haspra.example.com`) → populates `publicMcpUrl` and `allowedHosts` in `config.json`.
2. **Tunnel / Reverse Proxy mode:**
   - **`[1] Cloudflare Named Tunnel`** → auto-detects `<uuid>.json` in `~/.cloudflared`, sets `trustCloudflareHeaders: true`, and generates `~/.cloudflared/config.yml` (`keepAliveTimeout: 120s`, `http://127.0.0.1:5100`, catch-all `404`). *(Make sure you have already run `cloudflared tunnel login`, `cloudflared tunnel create <name>`, and `cloudflared tunnel route dns <name> <domain>` once.)*
   - **`[2] Cloudflare Quick Tunnel`** → quick testing without a custom domain (`cloudflared tunnel --url http://127.0.0.1:5100`).
   - **`[3] Caddy / Nginx / Reverse Proxy`** → sets `trustCloudflareHeaders: false` (see complete proxy templates in [README.md](../../README.md#public-https-exposure-5100-only)).
3. **Initial workspace (optional):** Register a logical alias + local path (validated immediately by Gate 2 `IWorkspacePathGuard`).
4. **SDLC Guardrail Bundle (`--sdlc-bundle builtin|none|<path>`):** Fresh installs (`haspra init` / `haspra setup`) enable the **Built-In Embedded SDLC Pack** by default (**zero Node.js** — 11 agents, 4 rules, 5 skills, native C# `BuiltInSdlcGuardrailEvaluator`, and native `verify_gate`). Resolution priority is `Custom SdlcBundlePath > Built-In Pack > SilentSkip`:
   - **Built-In Pack (`--sdlc-bundle builtin`, default on fresh installs):** Active immediately with zero external repos or Node.js required.
   - **Custom Local Bundle (`--sdlc-bundle <path>`):** Point to any custom directory (including `"~/.gemini"`) following the contract layout (`hooks/sdlc-guardrails.mjs`, `scripts/verify-gate.mjs`, and/or `agents/*.md`, `rules/*.md`, `skills/*/SKILL.md`).
   - **SilentSkip (`--sdlc-bundle none`):** Disables SDLC hooks/context loading while keeping all 5 core security gates active.
   *(Security note: `~/.gemini` is safe as `sdlcBundlePath`, but never register `~/.gemini` as a regular workspace.)*
5. **Credential Bootstrap (`secrets.dat`):** Prints 3 one-time secrets (**`OAuth Client ID`**, **`OAuth Client Secret`**, **`Static Bearer PAT`**) on first initialization.

Verify configuration anytime (`hooks/sdlc-guardrails.mjs` missing → exit `1`; `scripts/verify-gate.mjs` missing → warning, exit `0`):
```bash
haspra check-config
```

---

### Step 3 — Start as Background Service (`haspra service install`)

#### Windows (Task Scheduler + Native WinExe `haspraw.exe`)
```powershell
haspra service install
```
*(Creates a user logon task running native `WinExe` `haspraw.exe` — zero console window, no `conhost.exe`, no Admin/UAC prompt required. To also manage a Cloudflare Named Tunnel, prefer Cloudflare's official `cloudflared service install` or pass `--with-tunnel <tunnel-name-or-uuid>`.)*

#### Linux VPS (`systemd`)
```bash
# System-wide service (automatically runs under SUDO_USER, never as root):
sudo haspra service install

# Or rootless user systemd:
haspra service install --user
```
Access the VPS Admin Dashboard `:5101` locally via SSH port-forwarding:
```bash
ssh -N -L 5101:127.0.0.1:5101 user@your-vps
```

#### macOS (`launchd`)
```bash
haspra service install
```

> **Preview generated XML / systemd unit / plist before installing:** Add `--dry-run` (`haspra service install --dry-run`).

---

## Updating to New Releases (`haspra update`)

For security, **the running Haspra daemon stays 100% offline** and never silently downloads or executes updates in the background. Upgrade explicitly in 1 command whenever a new GitHub Release ships:

```bash
# Check for newer releases (no download):
haspra update --check

# Download, verify SHA-256 against SHA256SUMS.txt, atomically swap binary, and auto-restart service:
haspra update

# Skip automatic restart, or force restart even when already up to date:
haspra update --no-restart
haspra update --restart
```

- **Graceful shutdown, version check & manifest-tracked swap (Windows):** `haspra service restart`, `haspra update`, and `scripts/install.ps1` signal shutdown cooperatively via `EventWaitHandle` (`Local\Haspra.Daemon.Shutdown.<hash>`, zero `OpenProcess`/`Stop-Process`), atomically swap the multi-file bundle using `.haspra-bundle-manifest.json` (preserving sibling files and blocking reparse-point junctions), and verify the live version via `:5101/admin/api/health`.
- **Defense in depth:** Downloads only over HTTPS from official GitHub hosts (validating every redirect), constant-time SHA-256 verification (`FixedTimeEquals`) against `SHA256SUMS.txt`, Zip-Slip protection, and automatic rollback if Windows swap fails.
- **Check installed version:** `haspra --version`.

---

## Verify Public Tunnel Before Connecting MCP Clients

Replace `<domain>` with your public hostname:

```powershell
# 1. Public healthcheck -> must return 200 {"status":"ok"}
curl.exe -i https://<domain>/healthz

# 2. Admin port isolation -> BOTH MUST return 404 Not Found
curl.exe -i https://<domain>/
curl.exe -i https://<domain>/admin/api/state

# 3. OAuth 2.1 Discovery -> both must return valid 200 JSON
curl.exe -i https://<domain>/.well-known/oauth-protected-resource
curl.exe -i https://<domain>/.well-known/oauth-authorization-server
```

> **Cloudflare Note:** Do not place a **Cloudflare Access login screen** on the Haspra subdomain because MCP clients call `/.well-known/*`, `/oauth/token`, and `/mcp` server-to-server.

---

## Using the Admin Dashboard (`http://127.0.0.1:5101`)

Open **`http://127.0.0.1:5101`** in your local browser *(in Edge/Chrome you can also click **Install this site as an app** to run it as a standalone console window)*.

### 1. Enable Desktop Approval Alerts (Prevent Client Timeouts)
- Click **`Alerts: OFF`** in the top-right header → allow browser notifications → switches to **`Alerts: ON`**.
- Whenever an MCP client triggers `apply_edits`, `run_checks`, or `oauth_authorize` while `:5101` is in the background:
  - Tab title updates immediately to **`(1) Pending — Haspra`**.
  - A native OS **Toast Notification** appears (clicking it focuses the **Live Console** tab).
  - Notifications auto-dismiss as soon as the request is approved or rejected.

### 2. Manage Workspaces (`Workspaces & Security` Tab)
- Click **`+ Add Workspace`** (applies live without restarting Haspra):
  - **Logical Alias:** `^[a-z0-9][a-z0-9-]{1,31}$` (AI clients only see logical aliases, never disk paths).
  - **Policy:** `AskApprove` (read-only allowed automatically; writes/CLI require approval) or `ReadOnly`.
  - **Auto-Approve Override:** `FollowGlobal` | `AlwaysAsk` | `Safe`.
  - **Protected Branches:** Default `main, master, production` (writes on these branches are blocked at Gate 2 — switch to a feature branch before editing).
- **Live `SDLC Guardrail Bundle` Config:** Click **`Configure`** on the `SDLC Guardrail Bundle` row inside **Gate 2 Hard Security Boundaries** (`Use ~/.gemini`, `Clear (SilentSkip)`, and `Test Path`). Changes apply immediately and persist atomically to `config.json`.

### 3. Daily Controls (`Live Console` Tab)
- **Keyboard Shortcuts (top card):** `A` (*Approve Once*), `S` (*Approve for Session* — disabled on OAuth, `DELETE`, manifest files like `.csproj`/`package.json`, and subcommand-less CLI calls), `R` (*Reject* with optional guidance sent back to the AI client).
- **Auto-Approve (`OFF` / `Safe` / `Full`):** Always resets to `OFF` on boot; `Safe` only auto-approves non-manifest edits and standard checks (`dotnet build/test/format`, `npm test/run check|lint|test|build`, `verify_gate`); `oauth_authorize` is **never** auto-approved.
- **Loop Breaker & Panic Switch:** Loop Breaker resets Auto-Approve to `OFF` after `>10` mutations/60s or `3` consecutive failures; click **`Pause All Calls`** to reject all MCP traffic immediately at Gate 1.
- **Active Processes & Audit Trail:** Click **`Force-Stop`** to kill the entire subprocess tree (`WindowsJobObject` / POSIX process group) and **`Export JSONL`** to download audit history from SQLite `haspra.db`.
- **After Daemon Restart:** If an open tab receives `403 CSRF_INVALID`, click **`Reload Page`** on the persistent red banner.

---

## Connecting MCP Clients

### A. Gemini Web (OAuth 2.1 + PKCE — Recommended)
1. Open **`http://127.0.0.1:5101`** → **Workspaces & Security** → **Gemini Web OAuth 2.1 Connector** card (click **Rotate Client Secret (10m Grace)** if you need a fresh secret).
2. In **Gemini Web**, open **Connect to an MCP server**, enter **MCP Server URL** (`https://<domain>/mcp`), **Client ID**, & **Client secret** → click **Next**.
3. On **`http://127.0.0.1:5101`**, inspect the **`oauth_authorize`** card (`Client ID`, `Redirect Host`, `PKCE: S256`, `Source IP`) → click **`Approve Connection`**.
4. Your browser redirects back to Gemini Web → **Connected** (`Access 24h`, rotating `Refresh 30d`).

#### Enabling Guided SDLC Workflow in Gemini Web (Install Skill — Recommended)
Haspra separates **Hard Guardrails** from **Soft Orchestration** so the server never locks you into a specific SDLC methodology:
- **Hard Guardrails (Automatic at Gate 2):** Whenever `SdlcBundlePath` is linked, `sdlc-guardrails.mjs`, protected-branch locks, and `run_checks(preset: "verify_gate")` are enforced automatically on the local host without any client-side setup.
- **Soft Orchestration (Recommended Skill):** Because cloud AI clients start each new chat without reading your local workflow files automatically, install Haspra's bundle-agnostic skill ([`docs/skills/haspra-workspace-lead.md`](../skills/haspra-workspace-lead.md)) in **Gemini Web → Skills**:
  1. Open **`http://127.0.0.1:5101`** → **Workspaces & Security** → **Gemini Web OAuth 2.1 Connector** card.
  2. Click **`Copy Skill`** (or **`Preview`** to inspect the offline embedded Markdown) and paste it into a new Skill in Gemini Web.
  3. On every `@Haspra` task, the skill automatically calls `list_workspaces` and `load_sdlc_context(category: "catalog")`:
     - **`SilentSkip` (no bundle linked):** Follows each repository's `AGENTS.md`, `README.md`, and native build/test manifests.
     - **Custom or companion SDLC bundle linked:** Discovers and loads only the relevant `agents`, `rules`, and `skills` returned by your local catalog, and uses `verify_gate` when `hasVerifyGate: true`.

Example daily prompts once connected:
```text
@Haspra inspect workspace my-app and plan how to add rate limiting to the login endpoint.
@Haspra fix the failing unit tests in workspace my-app and verify with run_checks.
```

### B. Static Bearer PAT Clients (CLI / Cursor / Antigravity / `curl`)
```powershell
curl.exe -sS https://<domain>/mcp `
  -H "Authorization: Bearer haspra_live_<your-token>" `
  -H "Content-Type: application/json" `
  -H "Accept: application/json, text/event-stream" `
  -d "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}"
```

Streamable HTTP JSON config:
```json
{
  "mcpServers": {
    "haspra": {
      "url": "https://<domain>/mcp",
      "headers": {
        "Authorization": "Bearer haspra_live_<your-token>"
      }
    }
  }
}
```

---

## 8 MCP Tools Reference

| Tool | Category | Key Parameters | Security Behavior |
| :--- | :--- | :--- | :--- |
| **`list_workspaces`** | Read-Only | *(none)* | Auto `ALLOWED`; lists active workspaces, policies, Git branch, and protected-branch status. |
| **`batch_search`** | Read-Only | `workspace`, `queries` (`1..20`: `type`=`text`\|`regex`\|`glob`, `pattern`, `path?`, `outputMode?`) | Auto `ALLOWED`; enforces `.gitignore` & Hard Secret Denylist; `8.8 KB` cap (+ `spillId`). |
| **`quick_outline`** | Read-Only | `workspace`, `paths` (`1..30` relative paths) | Auto `ALLOWED`; returns symbol outlines `[startLine, endLine]` within `8.8 KB` budget. |
| **`read_slices`** | Read-Only | (`workspace` + `slices`: `1..20`) **XOR** (`spillId`, `startLine?`, `endLine?`) | Auto `ALLOWED`; reads bounded line ranges or paginates `spillId`. |
| **`git_status_diff`** | Read-Only | `workspace`, `mode` (`status`\|`diff_unstaged`\|`diff_staged`\|`diff_stat`), `path?` | Auto `ALLOWED`; strictly read-only git inspection with secret redaction. |
| **`load_sdlc_context`** | Read-Only | `category` (`catalog`\|`agent`\|`rule`\|`skill`), `name?` *(omit for `catalog`)* | Auto `ALLOWED`; lists available `agents`/`rules`/`skills` + `hasVerifyGate` (`catalog`) or reads markdown from `SdlcBundlePath` (`silent_skip` when unconfigured). |
| **`apply_edits`** | Mutating | `workspace`, `edits` (`1..50`: `path`, `op`=`edit`\|`create`\|`overwrite`\|`delete`, `content?`, `hunks?`), `dryRun?` | `dryRun: true` previews diff (`ALLOWED`). `dryRun: false` goes through Gates 2–5 (TOCTOU SHA-256 + `:5101` diff approval + atomic rollback). |
| **`run_checks`** | CLI Execution | `workspace`, (`preset: "verify_gate"`, `presetFlags?`) **XOR** (`executable`: `dotnet`\|`npm`\|`node`\|`python`\|`git`, `arguments?`), `cwd?`, `timeoutSeconds?` | Direct `ArgumentList` (no shell), scrubbed env, `SdlcGuardrailBridge` + Gates 3–5 + `Force-Stop`. |

---

## OS Data Directories & Troubleshooting

| OS | Data Directory (`config.json`, `secrets.dat`, `haspra.db`) | Cache / Spills |
| :--- | :--- | :--- |
| **Windows** | `%LOCALAPPDATA%\Haspra` | `%LOCALAPPDATA%\Haspra\cache\spills` |
| **Linux** | `${XDG_CONFIG_HOME:-~/.config}/haspra` | `${XDG_CACHE_HOME:-~/.cache}/haspra/spills` |
| **macOS** | `~/Library/Application Support/Haspra` | `~/Library/Caches/Haspra/spills` |

| Symptom / Error | Cause | Fix |
| :--- | :--- | :--- |
| `DEADLINE_EXCEEDED` in Gemini Web | Pending approval on `:5101` waited too long (~60s client timeout). | Enable **`Alerts: ON`** on `:5101` for OS Toast Notifications, or use **Approve for Session** / **Auto-Approve: Safe**. |
| `400 VALIDATION_FAILED` (`Host header ...`) | Public tunnel hostname missing from `allowedHosts`. | Re-run `haspra setup` or add the hostname to `allowedHosts` in `config.json`, then restart service. |
| `403 CSRF_INVALID` on `:5101` | Daemon restarted and rotated the per-boot CSRF nonce. | Click **`Reload Page`** on the red banner. |
| `429 Too Many Requests` (`Retry-After: 60`) | `>10` auth failures in `60s` from the same client IP. | Wait 60s, verify credentials, and confirm `trustCloudflareHeaders` matches your reverse proxy. |
| `PROTECTED_BRANCH` on `apply_edits` | Repository is checked out on `main`/`master`/`production`. | Switch to a feature branch (`git checkout -b ...`) or adjust `ProtectedBranches` in Edit Workspace. |
| `GUARDRAIL_BLOCKED` / `PATH_ESCAPE` | Command or path violated Gate 2 (`.git`, `.env`, secret files, DB CLI, shell injection). | Gate 2 is non-overridable by design. |
| macOS `SIGKILL` / Gatekeeper block | Binary quarantined or unsigned. | Use `scripts/install.sh` (automatic), or run `xattr -dr com.apple.quarantine ./haspra && codesign --force --sign - ./haspra`. |
