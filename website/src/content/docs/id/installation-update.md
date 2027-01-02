---
slug: installation-update
group: getting-started
title: Instalasi, Pemaketan & Self-Update
lead: Memahami pemaketan native lintas platform, image Docker OCI GHCR resmi, Built-In Embedded SDLC Pack & sinkronisasi klien, serta self-update eksplisit terverifikasi SHA-256.
headings:
  - id: packaging-layout
    text: Pemaketan Native Lintas Platform
    level: 2
  - id: docker-oci-registry
    text: Docker (GHCR OCI) & Official MCP Registry
    level: 2
  - id: optional-sdlc-setup
    text: Built-In SDLC Pack, Bundel Kustom & Sinkronisasi Klien
    level: 2
  - id: explicit-update
    text: Self-Update Eksplisit (Daemon 100% Offline)
    level: 2
keywords:
  - pemaketan
  - docker
  - ghcr
  - oci
  - server.json
  - winexe
  - haspraw
  - single-file
  - sdlc
  - built-in pack
  - clients sync
  - guardrail-check
  - update
  - sha-256
  - self-update
---

## Pemaketan Native Lintas Platform {#packaging-layout}

- **Windows (`win-x64`):** Bundel multi-file unpacked (`haspra-win-x64-bundle.zip`) berisi CLI `haspra.exe` dan daemon WinExe native `haspraw.exe` tanpa ekstraksi `%TEMP%` maupun jendela konsol.
- **Linux (`linux-x64`) & macOS (`osx-arm64`, `osx-x64`):** Binary single-file terkompresi dengan UI Admin tertanam, SDLC pack tertanam, dan pustaka `e_sqlite3` bawaan.

## Docker (GHCR OCI) & Official MCP Registry {#docker-oci-registry}

Selain binary native host, setiap rilis menerbitkan image OCI `--stdio` non-root ke GitHub Container Registry (`ghcr.io/kevinap29/haspra`) dari `deploy/glama.Dockerfile` beserta manifest root `server.json` (`io.github.kevinap29/haspra`):

```bash
# Tarik dan jalankan image OCI --stdio terpin dengan named volume persisten
docker pull ghcr.io/kevinap29/haspra:1.1.6
docker run -i --rm \
  -v haspra-data:/home/haspra/.config/haspra \
  -v /path/to/repo:/workspace:ro \
  ghcr.io/kevinap29/haspra:1.1.6

# Atau build lokal dari Dockerfile repositori
docker build -f deploy/glama.Dockerfile -t haspra:local .
```

> **Catatan:** Image OCI berjalan sebagai user non-root `haspra` terpin (`UID/GID 10001:10001`) dengan `git` minimal untuk `git_status_diff` dan deteksi protected branch Gate 2. Selalu utamakan Docker **named volume** (`-v haspra-data:/home/haspra/.config/haspra`) agar config/DB persisten saat container `--rm` dibuat ulang; jika memakai host bind mount Linux untuk `HASPRA_DATA_DIR`, siapkan ownership terlebih dulu (`chown -R 10001:10001 /host/haspra-data`). Untuk bridging repositori lokal penuh (SDK host, WinExe `haspraw.exe`, dan Konsol Admin `http://127.0.0.1:5101`), gunakan installer native host (`install.ps1` / `install.sh`).

## Built-In SDLC Pack, Bundel Kustom & Sinkronisasi Klien {#optional-sdlc-setup}

Haspra menyelesaikan guardrail SDLC dan `load_sdlc_context` dalam **prioritas 3 mode ketat**: **`Custom SdlcBundlePath` > `Built-In Embedded SDLC Pack` (`UseBuiltInSdlcPack: true`) > `SilentSkip`**:

- **Built-In Embedded SDLC Pack (Default Instalasi Baru, Bebas Node.js):** Membundel 11 agen SDLC, 4 aturan, 5 skill domain, dan `pack.manifest.json` (`skillTriggers`) di dalam binary `.NET 10`, berpasangan dengan guardrail C# native (`BuiltInSdlcGuardrailEvaluator` / `haspra guardrail-check`) serta `verify_gate` multi-stack + diff anti-slop scanner native. Agen `team-lead` bawaan otomatis mendeteksi `vaultra` MCP.
- **Sinkronisasi Klien IDE 7 Target Opt-In (`haspra clients sync`):** Ekspor paket bawaan ke `antigravity` (`~/.gemini` + `hooks.json` bebas Node.js memanggil `haspra guardrail-check`), `claude`, `codex`, `cursor`, `opencode`, `copilot`, atau `standard` (`.agents/`) dengan pelacakan kepemilikan SHA-256 `.haspra-managed.json` (`--dry-run`, `--force`, `--with-mcp-config`, `--no-hooks`).
- **Bundel Lokal Kustom (`SdlcBundlePath`):** Arahkan `--sdlc-bundle <path>` (atau Dasbor `:5101`) ke folder kustom mana pun yang berisi `hooks/sdlc-guardrails.mjs`, `scripts/verify-gate.mjs`, dan/atau `agents/*.md`, `rules/*.md`, `skills/*/SKILL.md`.
- **SilentSkip (`--sdlc-bundle none`):** Menonaktifkan hook SDLC sambil mempertahankan seluruh 5 gerbang keamanan inti. Konfigurasi lama `v1.0.x` tanpa `useBuiltInSdlcPack` tetap `SilentSkip` hingga diaktifkan lewat banner 1-klik di Konsol Admin.

## Self-Update Eksplisit (Daemon 100% Offline) {#explicit-update}

Daemon Haspra tidak pernah melakukan auto-update diam-diam di latar belakang. Jalankan pembaruan secara eksplisit (build single-file Linux/macOS otomatis melakukan preload dependensi pasca-swap dan mendelegasikan restart ke binary baru):

```bash
haspra update --check
haspra update                         # Unduh, verifikasi SHA-256, tukar atomik & restart layanan
haspra update --restart --sync-clients # Sekaligus menyegarkan paket klien IDE managed
haspra update --no-restart
```
