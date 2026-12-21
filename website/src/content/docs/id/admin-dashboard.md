---
slug: admin-dashboard
group: arch-sec
title: Dasbor Admin (:5101) & Kontrol Approval
lead: Gunakan Konsol Admin tertanam bebas-CDN di 127.0.0.1:5101 untuk menyetujui diff, mengelola workspace, mengatur SDLC Guardrail Bundle opsional, dan mengekspor log audit NDJSON.
headings:
  - id: approval-queue
    text: Antrean Approval & Desktop Alerts
    level: 2
  - id: workspace-controls
    text: Kebijakan Workspace & SDLC Guardrail Bundle Opsional
    level: 2
  - id: vps-ssh
    text: Mengakses :5101 di VPS Linux Jarak Jauh
    level: 2
keywords:
  - dasbor
  - admin
  - 5101
  - approval
  - diff
  - alerts
  - workspace
  - sdlc
  - ssh
  - ndjson
  - antigravity-custom-agents
---

<script>
	import Callout from '$lib/components/Callout.svelte';
</script>

## Antrean Approval & Desktop Alerts {#approval-queue}

Klik tombol **Alerts: OFF** → **Alerts: ON** di bilah atas untuk mengaktifkan notifikasi desktop native dan badge tab `(N)` saat klien AI meminta izin tulis atau cek CLI.

## Kebijakan Workspace & SDLC Guardrail Bundle Opsional {#workspace-controls}

- Ubah mode workspace antara `AskApprove` dan `ReadOnly`.
- Atur `AutoApproveOverride` (`FollowGlobal`, `AlwaysAsk`, `Safe`) serta Session Rules sementara di memori.
- Perbarui jalur `SdlcBundlePath` secara atomik melalui modal SDLC (mengirim event SSE `host_updated`).
- Salin atau pratinjau template Gemini Web Skill bundle-agnostic yang tertanam offline (`haspra-workspace-lead.md` via `GET /admin/api/settings/gemini-skill`) langsung dari kartu **Gemini Web OAuth 2.1 Connector**.

<Callout tone="info" title="SDLC Guardrail Bundle Bersifat 100% Opsional">
Haspra tetap berjalan normal tanpa bundel SDLC (<code>SilentSkip</code>) dengan seluruh 5 gerbang keamanan inti tetap aktif. Anda dapat memakainya lewat 2 cara:
</Callout>

- **Repo pendamping resmi ([https://github.com/kevinap29/antigravity-custom-agents](https://github.com/kevinap29/antigravity-custom-agents)):** Otomatis terdeteksi jika terpasang di `~/.gemini`, atau arahkan `SdlcBundlePath` ke clone lokal Anda. `SdlcBundleLayoutResolver` otomatis mengenali struktur flat, `plugins/antigravity-sdlc/...`, dan `~/.gemini/config/plugins/antigravity-sdlc/...`.
- **Repo atau folder kustom Anda sendiri:** Direktori mana pun dapat dipakai selama menyediakan path kontrak opsional: `hooks/sdlc-guardrails.mjs` (hook guardrail CLI), `scripts/verify-gate.mjs` (preset `verify_gate`), dan/atau `agents/*.md`, `rules/*.md`, `skills/*/SKILL.md` (untuk `load_sdlc_context`).

## Mengakses :5101 di VPS Linux Jarak Jauh {#vps-ssh}

```bash
ssh -N -L 5101:127.0.0.1:5101 user@ip-vps-anda
```
