---
slug: cli-troubleshooting
group: reference
title: Referensi CLI, Konfigurasi & Troubleshooting
lead: Daftar sub-perintah CLI, lokasi direktori data & cache per OS, referensi config.json (replace-semantics), serta langkah diagnostik cepat.
headings:
  - id: os-paths
    text: Direktori Data & Cache Default per OS
    level: 2
  - id: cli-commands
    text: Daftar Perintah CLI
    level: 2
  - id: config-reference
    text: Referensi config.json & Semantik Replace
    level: 2
  - id: common-fixes
    text: Troubleshooting Umum
    level: 2
keywords:
  - cli
  - troubleshooting
  - config.json
  - replace semantics
  - direktori data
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

## Direktori Data & Cache Default per OS {#os-paths}

| OS | Direktori Data (`config.json`, `haspra.db`, `secrets.dat`) | Cache / Spills |
| :--- | :--- | :--- |
| **Windows** | `%LOCALAPPDATA%\Haspra` | `%LOCALAPPDATA%\Haspra\cache` |
| **Linux** | `${XDG_CONFIG_HOME:-~/.config}/haspra` | `${XDG_CACHE_HOME:-~/.cache}/haspra` |
| **macOS** | `~/Library/Application Support/Haspra` | `~/Library/Caches/Haspra` |

Anda dapat menimpa direktori data kapan saja dengan menyetel `HASPRA_DATA_DIR=/path/kustom`.

## Daftar Perintah CLI {#cli-commands}

```bash
haspra                                                # Jalankan daemon MCP (:5100) + Admin (:5101)
haspra --stdio                                        # Jalankan server MCP stdio lokal (tanpa port terbuka, log ke stderr)
haspra --version                                      # Tampilkan versi & RID aktif
haspra help                                           # Tampilkan bantuan CLI
haspra init                                           # Buat config.json default & bootstrap rahasia
haspra setup [--non-interactive ...]                  # Wizard konfigurasi interaktif (--sdlc-bundle builtin|none|<path>)
haspra doctor [--json]                                # Diagnostik lintas-OS (port, secrets, SQLite WAL, rg, SDLC pack, klien)
haspra clients <detect|sync|unsync> [--targets ...]   # Sinkronisasi opt-in paket SDLC tertanam ke 7 klien IDE/agent
haspra guardrail-check                                # Evaluator guardrail PreToolUse stdin mandiri (bebas Node.js)
haspra check-config                                   # Validasi config.json & tampilkan diagnostik
haspra service install|uninstall|restart|status [--with-tunnel <id>] [--user] [--dry-run]
haspra update [--check] [--version vX.Y.Z] [--restart|--no-restart]
haspra token rotate --mode grace_10m|revoke_now
```

## Referensi config.json & Semantik Replace {#config-reference}

`config.json` menggunakan format JSON flat camelCase (tidak peka huruf besar/kecil melalui `HaspraOptionsBinder`).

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

<Callout tone="warn" title="Opsi Array Menggunakan Semantik Replace Ketat (Fail-Closed)">
Sejak v1.0.6, field bertipe array (<code>allowedHosts</code>, <code>allowedOrigins</code>, <code>allowedAdminHosts</code>, <code>oauth.allowedRedirectUriPatterns</code>, <code>workspaces</code>, dan <code>protectedBranches</code>) <strong>menimpa</strong> nilai bawaan alih-alih menggabungkannya. Menulis array kosong eksplisit <code>[]</code> menonaktifkan allowlist secara fail-closed; hilangkan key atau isi <code>null</code> untuk mempertahankan bawaan.
</Callout>

## Troubleshooting Umum {#common-fixes}

- **`403 Host Rejected` di `:5100`:** Jalankan `haspra check-config` dan pastikan `allowedHosts` memuat hostname publik Anda secara persis.
- **`ADMIN SESSION EXPIRED (CSRF_INVALID)` di `:5101`:** Nonce CSRF 256-bit per-boot berganti setiap kali daemon restart. Muat ulang (reload) tab `:5101` di browser untuk mengambil nonce terbaru.
- **Edit diblokir di Protected Branch (`WRITE LOCKED`):** Haspra menahan `apply_edits` selama workspace berada di branch terlindungi (`main`, `master`, `production`). Pindah ke feature branch di lokal (`git checkout -b feat/tugas-anda`) lalu ulangi.
- **OAuth `redirect_uri` ditolak untuk klien kustom:** Tambahkan pola callback klien ke `oauth.allowedRedirectUriPatterns` di `config.json`, jalankan `haspra check-config`, lalu restart daemon.
- **Timeout saat approval:** Pastikan `read_timeout` / `keepAliveTimeout` reverse proxy minimal `120d` (disarankan `180d`).
- **Diagnostik layanan Windows:** Jalankan `haspra service status` untuk memeriksa status tugas `haspraw.exe` tanpa kedipan konsol.
