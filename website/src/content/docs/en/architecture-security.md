---
slug: architecture-security
group: arch-sec
title: Dual-Port Architecture & 5 Security Gates
lead: How Haspra isolates public MCP traffic on :5100 from loopback-only administrative controls on :5101 and enforces 5 sequential security gates.
headings:
  - id: dual-port
    text: Dual-Port Kestrel Isolation
    level: 2
  - id: five-gates
    text: The 5 Security Gates
    level: 2
  - id: secret-storage-hardening
    text: OS Secret Protection & Preset Hardening
    level: 2
  - id: mcp-supervision
    text: Google Gemini Web MCP Supervision & Responsible Use
    level: 2
keywords:
  - architecture
  - dual-port
  - kestrel
  - gate 1
  - gate 2
  - gate 3
  - gate 4
  - gate 5
  - security
  - csrf
  - csp
  - toctou
  - wal
  - symlink
  - loop breaker
  - dpapi
  - unix 0600
  - no-custom-commands
  - gemini web
  - supervision
  - alwaysask
  - session rule ttl
---

## Dual-Port Kestrel Isolation {#dual-port}

Kestrel binds two isolated listeners inside the same daemon process:

- **`:5100` (Public MCP & OAuth 2.1):** Allows only `/mcp`, `/healthz`, `/.well-known/oauth-*`, and `/oauth/*`. Enforces `AllowedHosts`, `Origin` checks, tightened OAuth consent CSP (`base-uri 'self'; form-action 'self'; frame-ancestors 'none'`), 2 MiB body cap, and `429` rate-limiting. Returns `404` for `/admin/*`.
- **`127.0.0.1:5101` (Admin Console):** Enforces strict loopback `Host` header allowlist, zero CORS, `Sec-Fetch-Site` validation, per-boot 256-bit `X-Haspra-Csrf` nonce, and strict CSP.

## The 5 Security Gates {#five-gates}

| Gate | Enforcement | Key Controls |
| :--- | :--- | :--- |
| **Gate 1** | Authentication | `FixedTimeEquals` for `haspra_at_*` & `haspra_live_*`, Global Pause All Calls switch |
| **Gate 2** | Non-Overridable Guards | Canonical path, symlink/ADS/8.3 block, `.git/**` lock, Hard Secret Denylist, native C# `BuiltInSdlcGuardrailEvaluator` (`haspra guardrail-check`) or custom `sdlc-guardrails.mjs` |
| **Gate 3** | Policy & Loop Breaker | `AskApprove`/`ReadOnly`, `AlwaysAsk` hard lock, TTL-bounded Session Rules (`60m`), High-Risk manifest & pre-disk Anti-Slop `ERROR` hold, `>10` mutations/60s breaker (auto-clears Session Rules), `Full` mode auto-OFF TTL (`30m`) |
| **Gate 4** | Human Approval | Unified diff preview, SHA-256 pre-check, pre-disk Anti-Slop finding badges, 75s timeout (120s OAuth), 10s MCP heartbeats |
| **Gate 5** | Execution & Audit | Atomic TOCTOU write + rollback, `WindowsJobObject`/Force-Stop, `OutputRedactor` (`haspra_*`, Vaultra `vlt_*`, Muara `mur_*`, Bearer & PEM keys), SQLite WAL v2 |

## OS Secret Protection & Preset Hardening {#secret-storage-hardening}

- **Encrypted / Restricted Secret Storage (`secrets.dat`):** On Windows, OAuth client secrets and Static PATs are encrypted at rest via **Windows DPAPI** (`CurrentUser`). On Linux and macOS, `UnixFileModeSecretProtector` creates directories with `0700` and writes `secrets.dat` atomically using `UnixCreateMode = 0600` with fail-closed permission verification (eliminating umask race windows).
- **Hardened `verify_gate` Execution:** When `run_checks(preset: "verify_gate")` runs a linked `scripts/verify-gate.mjs` or the built-in native C# runner, Haspra automatically enforces `--no-custom-commands` so untrusted repository `.antigravity-sdlc.json` files cannot inject arbitrary verification commands during remote MCP sessions.
- **High-Risk Manifest & Pre-Disk Anti-Slop Protection:** Gate 3 excludes `.antigravity-sdlc.json` alongside build/package manifests (`*.csproj`, `package.json`, `nuget.config`, etc.) and any `apply_edits` diff containing objective Anti-Slop `ERROR` defects (`chat-leftover`, `truncation-placeholder`, `broken-empty-link`, `local-file-uri`) from `Auto-Approve (Safe)` and Session Rule fast-paths, always requiring explicit manual approval at Gate 4.

## Google Gemini Web MCP Supervision & Responsible Use {#mcp-supervision}

- **Official Protocol Alignment:** Haspra connects to **Google Gemini Web** exclusively through official **Remote MCP + OAuth 2.1 (`Connected Apps`)** endpoints. It performs **zero browser cookie/session extraction**, **zero IDE binary/ASAR patching**, and **zero multi-account pooling**.
- **Human-in-the-Loop Operational Boundaries:** Haspra is designed strictly for **single-user interactive sessions** supervised by a human developer (never for headless browser or bot automation over Gemini Web UI).
- **Untrusted Repository Isolation:** When inspecting third-party or untrusted repositories, keep Global Auto-Approve set to **`OFF`** or **`Safe`** and isolate sensitive workspaces with **`ReadOnly`** or **`AlwaysAsk`**. Starting in `v1.1.1`, **`AlwaysAsk`** acts as an absolute lock that bypasses and purges workspace Session Rules, `run_checks` Session Rules enforce strict Safe-allowlist parity, Session Rules expire automatically (`SessionRuleTtlMinutes`, default `60m`) and clear on Loop Breaker trips, and Global **`Full`** mode auto-downgrades to **`OFF`** after `AutoApproveFullTtlMinutes` (default `30m`).
