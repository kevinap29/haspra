---
slug: cli-troubleshooting
group: reference
title: Referensi CLI, Direktori Data OS & Troubleshooting
lead: Daftar sub-perintah CLI, lokasi direktori data & cache per OS, serta langkah diagnostik cepat.
headings:
  - id: os-paths
    text: Direktori Data & Cache Default per OS
    level: 2
  - id: cli-commands
    text: Daftar Perintah CLI
    level: 2
  - id: common-fixes
    text: Troubleshooting Umum
    level: 2
keywords:
  - cli
  - troubleshooting
  - direktori data
  - HASPRA_DATA_DIR
  - check-config
  - service
  - systemd
  - update
  - 403
  - timeout
  - haspraw
---

## Direktori Data & Cache Default per OS {#os-paths}

| OS | Direktori Data (`config.json`, `haspra.db`, `secrets.dat`) | Cache / Spills |
| :--- | :--- | :--- |
| **Windows** | `%LOCALAPPDATA%\Haspra` | `%LOCALAPPDATA%\Haspra\cache` |
| **Linux** | `${XDG_CONFIG_HOME:-~/.config}/haspra` | `${XDG_CACHE_HOME:-~/.cache}/haspra` |
| **macOS** | `~/Library/Application Support/Haspra` | `~/Library/Caches/Haspra` |

Anda dapat menimpa direktori data kapan saja dengan menyetel `HASPRA_DATA_DIR=/path/kustom`.

## Daftar Perintah CLI {#cli-commands}

```bash
haspra --version
haspra setup
haspra check-config
haspra service install|uninstall|restart|status [--with-tunnel <id>] [--user]
haspra update [--check] [--version vX.Y.Z] [--restart|--no-restart]
haspra token rotate --mode grace_10m|revoke_now
```

## Troubleshooting Umum {#common-fixes}

- **`403 Host Rejected` di `:5100`:** Jalankan `haspra check-config` dan pastikan `AllowedHosts` sesuai dengan hostname publik Anda.
- **Timeout saat approval:** Pastikan `read_timeout` / `keepAliveTimeout` reverse proxy minimal `120d` (disarankan `180d`).
- **Diagnostik layanan Windows:** Jalankan `haspra service status` untuk memeriksa status tugas `haspraw.exe`.
