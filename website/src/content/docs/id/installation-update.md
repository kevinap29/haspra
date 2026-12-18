---
slug: installation-update
group: getting-started
title: Instalasi, Pemaketan & Self-Update
lead: Memahami pemaketan native lintas platform, deteksi opsional bundel SDLC saat setup, dan mekanisme self-update eksplisit terverifikasi SHA-256.
headings:
  - id: packaging-layout
    text: Pemaketan Native Lintas Platform
    level: 2
  - id: optional-sdlc-setup
    text: Bundel Guardrail SDLC Opsional (SdlcBundlePath)
    level: 2
  - id: explicit-update
    text: Self-Update Eksplisit (Daemon 100% Offline)
    level: 2
keywords:
  - pemaketan
  - winexe
  - haspraw
  - single-file
  - sdlc
  - antigravity-custom-agents
  - update
  - sha-256
  - self-update
---

## Pemaketan Native Lintas Platform {#packaging-layout}

- **Windows (`win-x64`):** Bundel multi-file unpacked (`haspra-win-x64-bundle.zip`) berisi CLI `haspra.exe` dan daemon WinExe native `haspraw.exe` tanpa ekstraksi `%TEMP%` maupun jendela konsol.
- **Linux (`linux-x64`) & macOS (`osx-arm64`, `osx-x64`):** Binary single-file terkompresi dengan UI Admin tertanam dan pustaka `e_sqlite3` bawaan.

## Bundel Guardrail SDLC Opsional (SdlcBundlePath) {#optional-sdlc-setup}

Bundel Guardrail SDLC bersifat 100% opsional. Tanpanya, Haspra berjalan normal (`SilentSkip`) dengan seluruh 5 gerbang keamanan inti tetap aktif. Jika ingin memakainya, pilih salah satu dari 2 cara berikut:

- **Repo pendamping resmi ([https://github.com/kevinap29/antigravity-custom-agents](https://github.com/kevinap29/antigravity-custom-agents)):** Terdeteksi otomatis bila terpasang di `~/.gemini`, atau arahkan `--sdlc-bundle <path>` ke clone lokal Anda. `SdlcBundleLayoutResolver` otomatis mengenali struktur flat, `plugins/antigravity-sdlc/...`, dan `~/.gemini/config/plugins/antigravity-sdlc/...`.
- **Repo atau folder kustom Anda sendiri:** Direktori lokal apa pun yang berisi file kontrak opsional `hooks/sdlc-guardrails.mjs` (hook guardrail CLI), `scripts/verify-gate.mjs` (preset `verify_gate`), dan/atau `agents/*.md`, `rules/*.md`, `skills/*/SKILL.md` (untuk `load_sdlc_context`).

## Self-Update Eksplisit (Daemon 100% Offline) {#explicit-update}

Daemon Haspra tidak pernah melakukan auto-update diam-diam di latar belakang. Jalankan pembaruan secara eksplisit:

```bash
haspra update --check
haspra update              # Unduh, verifikasi SHA-256, tukar atomik & restart layanan
haspra update --no-restart
```
