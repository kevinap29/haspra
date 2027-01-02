---
slug: admin-dashboard
group: arch-sec
title: Admin Dashboard (:5101) & Approval Controls
lead: Use the embedded zero-CDN Admin Console on 127.0.0.1:5101 to approve diffs, manage workspaces, configure the optional SDLC Guardrail Bundle, and export NDJSON audit logs.
headings:
  - id: approval-queue
    text: Live Approval Queue, Shortcuts & Desktop Alerts
    level: 2
  - id: auto-approve-controls
    text: Auto-Approve Modes, High-Risk Manifests & Kill Switch
    level: 2
  - id: workspace-controls
    text: Workspace Policies & Optional SDLC Guardrail Bundle
    level: 2
  - id: vps-ssh
    text: Accessing :5101 on a Remote Linux VPS
    level: 2
keywords:
  - dashboard
  - admin
  - 5101
  - approval
  - shortcuts
  - diff
  - alerts
  - auto-approve
  - high-risk
  - force-stop
  - pause
  - workspaces
  - sdlc
  - ssh
  - ndjson
  - antigravity-custom-agents
---

<script>
	import Callout from '#lib/components/Callout.svelte';
</script>

## Live Approval Queue, Shortcuts & Desktop Alerts {#approval-queue}

Every mutating `apply_edits`, CLI `run_checks`, or OAuth 2.1 consent call pauses in the **Live Console** tab with a unified diff preview, SHA-256 pre-check status, and fail-closed countdown timer.

- **Desktop Alerts:** Click **Alerts: OFF** → **Alerts: ON** in the top bar to enable native browser notifications and `(N)` unread tab badges whenever a new approval arrives.
- **Keyboard Shortcuts (top approval card):** Press `A` for **Approve Once**, `S` for **Approve for Session** (when eligible), or `R` to **Reject** with any optional correction guidance you typed.
- **Active Processes & Force-Stop:** Running CLI checks stream live output tails and elapsed timers on the right panel with a one-click **Force-Stop** button (`WindowsJobObject` / POSIX process group kill).
- **Pre-Disk Anti-Slop Badges:** Before disk writes, `AtomicEditEngine.PrepareAsync` scans added lines in memory (with redacted snippets) and surfaces `ERROR` defects (`chat-leftover`, `truncation-placeholder`, `broken-empty-link`, `local-file-uri`) or `WARNING` advisories directly inside the approval card without `{@html}`.
- **Token Savings (30d) Telemetry (`GET /admin/api/telemetry`):** Backed by SQLite schema v2 (`raw_bytes` vs `returned_bytes`), the live SSE **Token Savings** card tracks total calls, spill counts, bytes saved, and estimated tokens saved across bounded tools (`batch_search`, `quick_outline`, `read_slices`, `git_status_diff`, `load_sdlc_context`, `run_checks`).

## Auto-Approve Modes, High-Risk Manifests & Kill Switch {#auto-approve-controls}

- **Global Auto-Approve (`OFF` / `Safe` / `Full`):** Keep `OFF` for full manual control, use `Safe` to auto-approve routine code edits and standard checks, or `Full` for Gate 2-validated automation (with live **Auto-OFF TTL countdown**, default `30m`, and Loop Breaker protection: `> 10` mutations/60s or `3` consecutive failures automatically reset to `OFF` and clear active Session Rules).
- **High-Risk Manifest & Anti-Slop Protection:** Even when `Safe` mode or Session Rules are active, edits targeting build/security manifests (`*.csproj`, `*.props`, `*.targets`, `package.json`, `nuget.config`, `global.json`, `dotnet-tools.json`, `.antigravity-sdlc.json`), file deletions (`DELETE`), and diffs flagged with objective Anti-Slop `ERROR` defects always stay manual at Gate 4.
- **Global Kill Switch:** Click **Pause All Calls** in the header to immediately block all incoming MCP requests at Gate 1 (`HASPRA_PAUSED`) until resumed.

## Workspace Policies & Optional SDLC Guardrail Bundle {#workspace-controls}

- Toggle workspace mode between `AskApprove` and `ReadOnly`, and manage per-workspace `ProtectedBranches` write locks.
- Configure `AutoApproveOverride` (`FollowGlobal`, `AlwaysAsk`, `Safe`) and inspect or clear temporary in-memory **Session Rules** (with live remaining TTL badges, default `60m`) from the slide-over drawer.
- Switch SDLC mode live via the **Configure** modal between **Built-In Pack** (11 agents, 4 rules, 5 skills, zero Node.js), **Custom Path** (with **Test Path** validation), and **SilentSkip** (broadcasts `host_updated` over SSE without restarting the daemon; existing `v1.0.x` configs also get a 1-click Option 1A migration banner). See [Installation, Packaging & Self-Update](../installation-update/#optional-sdlc-setup) for full SDLC pack details.
- Copy or preview the offline embedded bundle-agnostic Gemini Web skill (`haspra-workspace-lead.md` via `GET /admin/api/settings/gemini-skill`) directly from the **Gemini Web OAuth 2.1 Connector** card.

<Callout tone="info" title="SDLC Guardrail Bundle Is 100% Optional">
Haspra runs normally without an SDLC bundle (<code>SilentSkip</code>) while all 5 core security gates remain fully enforced.
</Callout>

## Accessing :5101 on a Remote Linux VPS {#vps-ssh}

```bash
ssh -N -L 5101:127.0.0.1:5101 user@your-vps-ip
```
