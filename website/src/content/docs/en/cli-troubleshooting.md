---
slug: cli-troubleshooting
group: reference
title: CLI Reference, Configuration & Troubleshooting
lead: All CLI subcommands, default OS data/cache directories, config.json replace-semantics reference, and quick diagnostics.
headings:
  - id: os-paths
    text: Default OS Data & Cache Directories
    level: 2
  - id: cli-commands
    text: CLI Subcommands
    level: 2
  - id: config-reference
    text: config.json Reference & Replace Semantics
    level: 2
  - id: common-fixes
    text: Quick Troubleshooting
    level: 2
keywords:
  - cli
  - troubleshooting
  - config.json
  - replace semantics
  - data dir
  - HASPRA_DATA_DIR
  - check-config
  - init
  - service
  - systemd
  - update
  - 403
  - csrf
  - protected branch
  - oauth redirect
  - timeout
  - haspraw
---

<script>
	import Callout from '#lib/components/Callout.svelte';
</script>

## Default OS Data & Cache Directories {#os-paths}

| OS | Data Directory (`config.json`, `haspra.db`, `secrets.dat`) | Cache / Spills |
| :--- | :--- | :--- |
| **Windows** | `%LOCALAPPDATA%\Haspra` | `%LOCALAPPDATA%\Haspra\cache` |
| **Linux** | `${XDG_CONFIG_HOME:-~/.config}/haspra` | `${XDG_CACHE_HOME:-~/.cache}/haspra` |
| **macOS** | `~/Library/Application Support/Haspra` | `~/Library/Caches/Haspra` |

Override the data directory anytime by setting `HASPRA_DATA_DIR=/custom/path`.

## CLI Subcommands {#cli-commands}

```bash
haspra                                                # Start MCP (:5100) + Admin (:5101) daemon
haspra --stdio                                        # Start local stdio MCP server (zero open ports, logs to stderr)
haspra --version                                      # Print version & current RID
haspra help                                           # Show CLI help
haspra init                                           # Create default config.json & bootstrap secrets
haspra setup [--non-interactive ...]                  # Interactive setup wizard (--sdlc-bundle builtin|none|<path>)
haspra doctor [--json]                                # Cross-OS diagnostics (ports, secrets, SQLite WAL, rg, SDLC pack, clients)
haspra clients <detect|sync|unsync> [--targets ...]   # Opt-in sync of built-in SDLC pack to 7 IDE/agent clients
haspra guardrail-check                                # Standalone PreToolUse stdin guardrail evaluator (zero Node.js)
haspra check-config                                   # Validate config.json & print diagnostics
haspra service install|uninstall|restart|status [--with-tunnel <id>] [--user] [--dry-run]
haspra update [--check] [--version vX.Y.Z] [--restart|--no-restart]
haspra token rotate --mode grace_10m|revoke_now
```

## config.json Reference & Replace Semantics {#config-reference}

`config.json` uses flat camelCase JSON keys (case-insensitive via `HaspraOptionsBinder`).

```json
{
  "mcpPort": 5100,
  "adminPort": 5101,
  "publicMcpUrl": "https://haspra.example.com/mcp",
  "allowedHosts": ["127.0.0.1", "localhost", "haspra.example.com"],
  "allowedOrigins": [],
  "allowedAdminHosts": ["127.0.0.1:5101", "localhost:5101", "[::1]:5101"],
  "trustCloudflareHeaders": true,
  "sdlcBundlePath": null,
  "useBuiltInSdlcPack": true,
  "approvalTimeoutSeconds": 75,
  "sessionRuleTtlMinutes": 60,
  "autoApproveFullTtlMinutes": 30,
  "oauth": {
    "accessTokenTtlHours": 24,
    "refreshTokenTtlDays": 30,
    "authorizeTimeoutSeconds": 120,
    "allowedRedirectUriPatterns": [
      "https://*.google.com/*",
      "https://*.googleusercontent.com/*",
      "http://127.0.0.1:*/*",
      "http://localhost:*/*"
    ]
  }
}
```

<Callout tone="warn" title="List Options Use Strict Replace Semantics (Fail-Closed)">
Since v1.0.6, list fields (<code>allowedHosts</code>, <code>allowedOrigins</code>, <code>allowedAdminHosts</code>, <code>oauth.allowedRedirectUriPatterns</code>, <code>workspaces</code>, and <code>protectedBranches</code>) <strong>replace</strong> built-in defaults instead of appending to them. Passing an explicit empty array <code>[]</code> disables the allowlist fail-closed; omit a key or set it to <code>null</code> to keep the defaults.
</Callout>

## Quick Troubleshooting {#common-fixes}

- **`403 Host Rejected` on `:5100`:** Run `haspra check-config` and confirm `allowedHosts` includes your exact public hostname.
- **`ADMIN SESSION EXPIRED (CSRF_INVALID)` on `:5101`:** The per-boot 256-bit CSRF nonce rotates every time the daemon restarts. Reload the `:5101` browser tab to fetch the new nonce.
- **Write blocked on a Protected Branch (`WRITE LOCKED`):** Haspra blocks `apply_edits` while a workspace is checked out on a protected branch (`main`, `master`, `production`). Switch to a feature branch locally (`git checkout -b feat/your-task`) and retry.
- **OAuth `redirect_uri` rejected for a custom client:** Add the client's callback wildcard to `oauth.allowedRedirectUriPatterns` in `config.json`, run `haspra check-config`, and restart the daemon.
- **Timeout during approval:** Ensure reverse proxy `read_timeout` / `keepAliveTimeout` is at least `120s` (`180s` recommended).
- **Windows service diagnostics:** Run `haspra service status` to inspect `haspraw.exe` task state without console flashes.
