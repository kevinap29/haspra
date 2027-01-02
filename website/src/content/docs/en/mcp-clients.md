---
slug: mcp-clients
group: ops-clients
title: Connecting MCP Clients (Gemini Web & Static PAT)
lead: Connect Gemini Web via OAuth 2.1 + PKCE with local consent, or configure CLI/IDE clients with a Static Bearer PAT.
headings:
  - id: gemini-oauth
    text: Gemini Web (Remote MCP + OAuth 2.1)
    level: 2
  - id: gemini-skill
    text: Enabling Guided SDLC Workflow in Gemini Web (Recommended Skill)
    level: 2
  - id: static-pat
    text: CLI, Cursor & Antigravity (Static Bearer PAT)
    level: 2
  - id: pairing-with-vaultra
    text: Pairing Haspra with Vaultra MCP (Cross-Session Memory)
    level: 2
  - id: pairing-with-muara
    text: Pairing Haspra with Muara Gateway (Unified MCP Proxy)
    level: 2
  - id: rotate-pat
    text: Rotating Static PAT Safely
    level: 2
keywords:
  - gemini
  - oauth
  - pkce
  - skill
  - sdlc
  - catalog
  - pat
  - bearer
  - cursor
  - antigravity
  - token rotate
  - mcp clients
---

## Gemini Web (Remote MCP + OAuth 2.1) {#gemini-oauth}

- Add Remote MCP Server URL: `https://haspra.example.com/mcp`
- Enter the **OAuth Client ID** and **OAuth Client Secret** printed by `haspra setup`.
- Approve the 120-second OAuth consent prompt inside `http://127.0.0.1:5101` to issue short-lived `haspra_at_*` tokens.

## Enabling Guided SDLC Workflow in Gemini Web (Recommended Skill) {#gemini-skill}

Haspra separates **Hard Guardrails** from **Soft Orchestration** so you are never locked into a single SDLC framework:

- **Hard Guardrails (Automatic at Gate 2):** In Built-In SDLC Pack mode (`haspra guardrail-check` + native C# `verify_gate`) or when a custom `SdlcBundlePath` is linked, DB-First locks, protected-branch checks, and `run_checks(preset: "verify_gate")` run automatically on your local daemon.
- **Soft Orchestration (Bundle-Agnostic Skill):** Haspra sends bundle-agnostic `ServerInstructions` during MCP `initialize`, and ships an offline embedded Gemini Web skill template (`haspra-workspace-lead.md`) so every new chat automatically follows safe workspace discovery:
  1. Open `http://127.0.0.1:5101` → **Workspaces & Security** → **Gemini Web OAuth 2.1 Connector**.
  2. Click **Copy Skill** (or **Preview**) and paste the Markdown into **Gemini Web → Skills**.
  3. On each `@Haspra` prompt, Gemini Web calls `list_workspaces` and `load_sdlc_context(category: "catalog")` — adapting cleanly to `SilentSkip` (repo `AGENTS.md`/`README.md`), your own custom SDLC folder, or a companion bundle without hardcoded filenames.

```text
@Haspra inspect workspace my-app and plan how to add rate limiting to the login endpoint.
@Haspra fix the failing unit tests in workspace my-app and verify with run_checks.
```

## CLI, Cursor & Antigravity (Static Bearer PAT) {#static-pat}

For Cursor / Claude HTTP clients use `"url"`; for Antigravity IDE (`~/.gemini/antigravity/mcp_config.json`) use `"serverUrl"` (which `haspra clients sync --targets antigravity --with-mcp-config` writes automatically):

```json
{
  "mcpServers": {
    "haspra": {
      "serverUrl": "https://haspra.example.com/mcp",
      "headers": {
        "Authorization": "Bearer haspra_live_your_token_here"
      }
    }
  }
}
```

## Pairing Haspra with Vaultra MCP (Cross-Session Memory) {#pairing-with-vaultra}

Pair **Haspra** (local workspace execution & 5-Gate security) with **[Vaultra MCP](https://kevinap29.github.io/vaultra/)** (persistent cross-session blueprints, architectural decisions & patterns) in the same client config. Keep the server key named `"vaultra"` so Haspra's Built-In SDLC Pack (`team-lead` & `TEAM_LEAD_OPTIONAL_GATES`) auto-detects it in Phase 0 (`memory_search`) and Phase 5 (`memory_store`):

```json
{
  "mcpServers": {
    "haspra": {
      "serverUrl": "http://127.0.0.1:5100/mcp",
      "headers": {
        "Authorization": "Bearer <YOUR_HASPRA_PAT>"
      }
    },
    "vaultra": {
      "serverUrl": "https://vaultra.example.com/mcp",
      "headers": {
        "Authorization": "Bearer <YOUR_VAULTRA_PAT>"
      }
    }
  }
}
```

`haspra clients sync --with-mcp-config` merges only `mcpServers.haspra` and leaves your `vaultra` entry untouched. Both servers also redact each other's token prefixes (`haspra_*`, `vlt_*`, and `mur_*`) automatically.

## Pairing Haspra with Muara Gateway (Unified MCP Proxy) {#pairing-with-muara}

Haspra works natively as a Streamable HTTP upstream behind **[Muara Gateway](https://github.com/kevinap29/muara)** (`Stateless = true`, PAT Bearer authentication). When routing Haspra through Muara, apply these two operational settings:

- **Raise Muara Upstream `CallTimeoutSec` Above Gate 4 Timeout:** Haspra's default `ApprovalTimeoutSeconds` is `75s`, whereas Muara's default `CallTimeoutSec` is `60s`. In Muara's Admin UI, set the Haspra upstream `CallTimeoutSec` to `180` seconds (or higher) so `apply_edits` and `run_checks` do not hit `UPSTREAM_TIMEOUT` while waiting for manual approval in `:5101`.
- **Docker Compose Bridge Mode (`AllowedHosts`):** If Muara runs in Docker Compose bridge mode calling `http://host.docker.internal:5100/mcp`, add `host.docker.internal` to Haspra's `AllowedHosts` in `config.json` (default is `127.0.0.1` and `localhost`).

Haspra's `OutputRedactor` automatically scrubs Muara's `mur_{live,at,rt,sec,code,sess,poll}_*` token prefixes, and the Built-In SDLC Pack detects companion tools (Vaultra, GitHub Read-Only, Svelte, Context7, Microsoft Learn Docs) through Muara without false Silent Skip.

## Rotating Static PAT Safely {#rotate-pat}

```bash
haspra token rotate --mode grace_10m
haspra token rotate --mode revoke_now
```
