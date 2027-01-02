---
slug: installation-update
group: getting-started
title: Installation, Packaging & Self-Update
lead: Understand platform-split native packaging, official GHCR Docker OCI images, the Built-In Embedded SDLC Pack & client sync, and explicit SHA-256-verified self-updates.
headings:
  - id: packaging-layout
    text: Platform-Split Native Packaging
    level: 2
  - id: docker-oci-registry
    text: Docker (GHCR OCI) & Official MCP Registry
    level: 2
  - id: optional-sdlc-setup
    text: Built-In SDLC Pack, Custom Bundle & Client Sync
    level: 2
  - id: explicit-update
    text: Explicit Self-Update (100% Offline Daemon)
    level: 2
keywords:
  - packaging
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

## Platform-Split Native Packaging {#packaging-layout}

- **Windows (`win-x64`):** Unpacked multi-file bundle (`haspra-win-x64-bundle.zip`) containing `haspra.exe` CLI and native WinExe background daemon `haspraw.exe` with zero `%TEMP%` self-extraction or console flash.
- **Linux (`linux-x64`) & macOS (`osx-arm64`, `osx-x64`):** Compressed self-contained single-file binaries with embedded Admin UI resources, embedded SDLC pack, and bundled `e_sqlite3`.

## Docker (GHCR OCI) & Official MCP Registry {#docker-oci-registry}

Alongside native host binaries, every release publishes a non-root `--stdio` OCI image to GitHub Container Registry (`ghcr.io/kevinap29/haspra`) backed by `deploy/glama.Dockerfile` and the root `server.json` manifest (`io.github.kevinap29/haspra`):

```bash
# Pull and run the pinned OCI --stdio image directly with persistent named volume
docker pull ghcr.io/kevinap29/haspra:1.1.6
docker run -i --rm \
  -v haspra-data:/home/haspra/.config/haspra \
  -v /path/to/repo:/workspace:ro \
  ghcr.io/kevinap29/haspra:1.1.6

# Or build locally from the repository Dockerfile
docker build -f deploy/glama.Dockerfile -t haspra:local .
```

> **Note:** The OCI image runs as pinned non-root user `haspra` (`UID/GID 10001:10001`) with minimal `git` installed for `git_status_diff` and Gate 2 protected-branch detection. Always prefer a Docker **named volume** (`-v haspra-data:/home/haspra/.config/haspra`) so config/DB persist across `--rm` restarts; if you use a Linux host bind mount for `HASPRA_DATA_DIR`, pre-assign ownership (`chown -R 10001:10001 /host/haspra-data`). For full local repository bridging (host SDKs, native WinExe `haspraw.exe`, and `http://127.0.0.1:5101` Admin Console), prefer the native host installers (`install.ps1` / `install.sh`).

## Built-In SDLC Pack, Custom Bundle & Client Sync {#optional-sdlc-setup}

Haspra resolves SDLC guardrails and `load_sdlc_context` strictly in **3-mode priority order**: **`Custom SdlcBundlePath` > `Built-In Embedded SDLC Pack` (`UseBuiltInSdlcPack: true`) > `SilentSkip`**:

- **Built-In Embedded SDLC Pack (Default on New Installs, Zero Node.js):** Bundles 11 SDLC agents, 4 rules, 5 domain skills, and `pack.manifest.json` (`skillTriggers`) inside the `.NET 10` binary, paired with native C# guardrails (`BuiltInSdlcGuardrailEvaluator` / `haspra guardrail-check`) and native C# multi-stack `verify_gate` + diff anti-slop scanner. Embedded `team-lead` auto-detects `vaultra` MCP automatically.
- **Opt-In 7-Target IDE Client Sync (`haspra clients sync`):** Export the built-in pack to `antigravity` (`~/.gemini` + zero-Node `hooks.json` calling `haspra guardrail-check`), `claude`, `codex`, `cursor`, `opencode`, `copilot`, or `standard` (`.agents/`) with `.haspra-managed.json` SHA-256 ownership protection (`--dry-run`, `--force`, `--with-mcp-config`, `--no-hooks`).
- **Custom Local Bundle (`SdlcBundlePath`):** Point `--sdlc-bundle <path>` (or Dashboard `:5101`) to any custom directory containing `hooks/sdlc-guardrails.mjs`, `scripts/verify-gate.mjs`, and/or `agents/*.md`, `rules/*.md`, `skills/*/SKILL.md` (`SdlcBundleLayoutResolver` supports flat, `plugins/antigravity-sdlc/...`, and `~/.gemini/config/plugins/...` layouts).
- **SilentSkip (`--sdlc-bundle none`):** Disables SDLC hooks while keeping all 5 core security gates active. Existing `v1.0.x` configs without `useBuiltInSdlcPack` stay `SilentSkip` until opted in via the Admin Console 1-click banner.

## Explicit Self-Update (100% Offline Daemon) {#explicit-update}

Haspra never performs silent background auto-updates. Trigger upgrades explicitly whenever a new GitHub Release is available (non-Windows single-file builds preload post-swap dependencies and delegate restarts to the freshly swapped binary cleanly):

```bash
haspra update --check
haspra update                         # Downloads, verifies SHA-256, swaps atomically & restarts service
haspra update --restart --sync-clients # Also refreshes opted-in managed IDE client packs
haspra update --no-restart
```
