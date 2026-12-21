---
slug: admin-dashboard
group: arch-sec
title: Admin Dashboard (:5101) & Approval Controls
lead: Use the embedded zero-CDN Admin Console on 127.0.0.1:5101 to approve diffs, manage workspaces, configure the optional SDLC Guardrail Bundle, and export NDJSON audit logs.
headings:
  - id: approval-queue
    text: Live Approval Queue & Desktop Alerts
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
  - diff
  - alerts
  - workspaces
  - sdlc
  - ssh
  - ndjson
  - antigravity-custom-agents
---

<script>
	import Callout from '$lib/components/Callout.svelte';
</script>

## Live Approval Queue & Desktop Alerts {#approval-queue}

Click **Alerts: OFF** → **Alerts: ON** in the top bar to enable native browser notifications and `(N)` unread tab badges whenever an AI client requests a write or CLI check.

## Workspace Policies & Optional SDLC Guardrail Bundle {#workspace-controls}

- Toggle workspace mode between `AskApprove` and `ReadOnly`.
- Configure `AutoApproveOverride` (`FollowGlobal`, `AlwaysAsk`, `Safe`) and temporary in-memory Session Rules.
- Update `SdlcBundlePath` atomically via the SDLC modal (broadcasts `host_updated` over SSE).
- Copy or preview the offline embedded bundle-agnostic Gemini Web skill (`haspra-workspace-lead.md` via `GET /admin/api/settings/gemini-skill`) directly from the **Gemini Web OAuth 2.1 Connector** card.

<Callout tone="info" title="SDLC Guardrail Bundle Is 100% Optional">
Haspra runs normally without an SDLC bundle (<code>SilentSkip</code>) and all 5 core security gates stay fully active. Enable it anytime using one of two approaches:
</Callout>

- **Official companion repo ([https://github.com/kevinap29/antigravity-custom-agents](https://github.com/kevinap29/antigravity-custom-agents)):** Auto-detected at `~/.gemini`, or point `SdlcBundlePath` to a local clone. `SdlcBundleLayoutResolver` auto-resolves flat layouts, `plugins/antigravity-sdlc/...`, and `~/.gemini/config/plugins/antigravity-sdlc/...`.
- **Your own custom repo or local folder:** Any folder works as long as it provides the optional contract paths: `hooks/sdlc-guardrails.mjs` (CLI guardrail hook), `scripts/verify-gate.mjs` (`verify_gate` preset), and/or `agents/*.md`, `rules/*.md`, `skills/*/SKILL.md` (for `load_sdlc_context`).

## Accessing :5101 on a Remote Linux VPS {#vps-ssh}

```bash
ssh -N -L 5101:127.0.0.1:5101 user@your-vps-ip
```
