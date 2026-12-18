---
slug: installation-update
group: getting-started
title: Installation, Packaging & Self-Update
lead: Understand platform-split native packaging, optional SDLC bundle detection during setup, and explicit SHA-256-verified self-updates.
headings:
  - id: packaging-layout
    text: Platform-Split Native Packaging
    level: 2
  - id: optional-sdlc-setup
    text: Optional SDLC Guardrail Bundle (SdlcBundlePath)
    level: 2
  - id: explicit-update
    text: Explicit Self-Update (100% Offline Daemon)
    level: 2
keywords:
  - packaging
  - winexe
  - haspraw
  - single-file
  - sdlc
  - antigravity-custom-agents
  - update
  - sha-256
  - self-update
---

## Platform-Split Native Packaging {#packaging-layout}

- **Windows (`win-x64`):** Unpacked multi-file bundle (`haspra-win-x64-bundle.zip`) containing `haspra.exe` CLI and native WinExe background daemon `haspraw.exe` with zero `%TEMP%` self-extraction or console flash.
- **Linux (`linux-x64`) & macOS (`osx-arm64`, `osx-x64`):** Compressed self-contained single-file binaries with embedded Admin UI resources and bundled `e_sqlite3`.

## Optional SDLC Guardrail Bundle (SdlcBundlePath) {#optional-sdlc-setup}

The SDLC Guardrail Bundle is 100% optional. Without it, Haspra silently skips bundle hooks (`SilentSkip`) while keeping all 5 core security gates active. If you want SDLC guardrails or `load_sdlc_context`, connect either:

- **Official companion repo ([https://github.com/kevinap29/antigravity-custom-agents](https://github.com/kevinap29/antigravity-custom-agents)):** Auto-detected if installed at `~/.gemini`, or pass `--sdlc-bundle <path>` to a local clone. `SdlcBundleLayoutResolver` auto-resolves flat layouts, `plugins/antigravity-sdlc/...`, and `~/.gemini/config/plugins/antigravity-sdlc/...`.
- **Your own custom repo or local folder:** Any directory containing optional contract files `hooks/sdlc-guardrails.mjs` (CLI guardrail hook), `scripts/verify-gate.mjs` (`verify_gate` preset), and/or `agents/*.md`, `rules/*.md`, `skills/*/SKILL.md` (for `load_sdlc_context`).

## Explicit Self-Update (100% Offline Daemon) {#explicit-update}

Haspra never performs silent background auto-updates. Trigger upgrades explicitly whenever a new GitHub Release is available:

```bash
haspra update --check
haspra update              # Downloads, verifies SHA-256, swaps atomically & restarts service
haspra update --no-restart
```
