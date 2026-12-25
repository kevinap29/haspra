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
---

## Dual-Port Kestrel Isolation {#dual-port}

Kestrel binds two isolated listeners inside the same daemon process:

- **`:5100` (Public MCP & OAuth 2.1):** Allows only `/mcp`, `/healthz`, `/.well-known/oauth-*`, and `/oauth/*`. Enforces `AllowedHosts`, `Origin` checks, 2 MiB body cap, and `429` rate-limiting. Returns `404` for `/admin/*`.
- **`127.0.0.1:5101` (Admin Console):** Enforces strict loopback `Host` header allowlist, zero CORS, `Sec-Fetch-Site` validation, per-boot 256-bit `X-Haspra-Csrf` nonce, and strict CSP.

## The 5 Security Gates {#five-gates}

| Gate | Enforcement | Key Controls |
| :--- | :--- | :--- |
| **Gate 1** | Authentication | `FixedTimeEquals` for `haspra_at_*` & `haspra_live_*`, Global Pause All Calls switch |
| **Gate 2** | Non-Overridable Guards | Canonical path, symlink/ADS/8.3 block, `.git/**` lock, Hard Secret Denylist, `sdlc-guardrails.mjs` |
| **Gate 3** | Policy & Loop Breaker | `AskApprove`/`ReadOnly`, `AutoApproveOverride`, Session Rules, High-Risk manifest hold, `>10` mutations/60s breaker |
| **Gate 4** | Human Approval | Unified diff preview, SHA-256 pre-check, 75s timeout (120s OAuth), 10s MCP heartbeats |
| **Gate 5** | Execution & Audit | Atomic TOCTOU write + rollback, `WindowsJobObject`/Force-Stop, Output Redactor, SQLite WAL |

## OS Secret Protection & Preset Hardening {#secret-storage-hardening}

- **Encrypted / Restricted Secret Storage (`secrets.dat`):** On Windows, OAuth client secrets and Static PATs are encrypted at rest via **Windows DPAPI** (`CurrentUser`). On Linux and macOS, `UnixFileModeSecretProtector` creates directories with `0700` and writes `secrets.dat` atomically using `UnixCreateMode = 0600` with fail-closed permission verification (eliminating umask race windows).
- **Hardened `verify_gate` Execution:** When `run_checks(preset: "verify_gate")` runs a linked `scripts/verify-gate.mjs`, Haspra automatically appends `--no-custom-commands` so untrusted repository `.antigravity-sdlc.json` files cannot inject arbitrary verification commands during remote MCP sessions.
- **High-Risk Manifest Classification:** Gate 3 excludes `.antigravity-sdlc.json` alongside build/package manifests (`*.csproj`, `package.json`, `nuget.config`, etc.) from `Auto-Approve (Safe)` and Session Rule fast-paths, always requiring explicit manual approval.
