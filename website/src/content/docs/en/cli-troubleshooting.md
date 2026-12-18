---
slug: cli-troubleshooting
group: reference
title: CLI Reference, OS Data Dirs & Troubleshooting
lead: All CLI subcommands, default OS data/cache paths, and quick diagnostics.
headings:
  - id: os-paths
    text: Default OS Data & Cache Directories
    level: 2
  - id: cli-commands
    text: CLI Subcommands
    level: 2
  - id: common-fixes
    text: Quick Troubleshooting
    level: 2
keywords:
  - cli
  - troubleshooting
  - data dir
  - HASPRA_DATA_DIR
  - check-config
  - service
  - systemd
  - update
  - 403
  - timeout
  - haspraw
---

## Default OS Data & Cache Directories {#os-paths}

| OS | Data Directory (`config.json`, `haspra.db`, `secrets.dat`) | Cache / Spills |
| :--- | :--- | :--- |
| **Windows** | `%LOCALAPPDATA%\Haspra` | `%LOCALAPPDATA%\Haspra\cache` |
| **Linux** | `${XDG_CONFIG_HOME:-~/.config}/haspra` | `${XDG_CACHE_HOME:-~/.cache}/haspra` |
| **macOS** | `~/Library/Application Support/Haspra` | `~/Library/Caches/Haspra` |

Override the data directory anytime by setting `HASPRA_DATA_DIR=/custom/path`.

## CLI Subcommands {#cli-commands}

```bash
haspra --version
haspra setup
haspra check-config
haspra service install|uninstall|restart|status [--with-tunnel <id>] [--user]
haspra update [--check] [--version vX.Y.Z] [--restart|--no-restart]
haspra token rotate --mode grace_10m|revoke_now
```

## Quick Troubleshooting {#common-fixes}

- **`403 Host Rejected` on `:5100`:** Run `haspra check-config` and confirm `AllowedHosts` matches your public hostname.
- **Timeout during approval:** Ensure reverse proxy `read_timeout` / `keepAliveTimeout` is at least `120s` (`180s` recommended).
- **Windows service diagnostics:** Run `haspra service status` to inspect `haspraw.exe` task state without console flashes.
