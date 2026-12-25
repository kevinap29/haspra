---
slug: admin-dashboard
group: arch-sec
title: Dasbor Admin (:5101) & Kontrol Approval
lead: Gunakan Konsol Admin tertanam bebas-CDN di 127.0.0.1:5101 untuk menyetujui diff, mengelola workspace, mengatur SDLC Guardrail Bundle opsional, dan mengekspor log audit NDJSON.
headings:
  - id: approval-queue
    text: Antrean Approval, Pintasan Keyboard & Desktop Alerts
    level: 2
  - id: auto-approve-controls
    text: Mode Auto-Approve, Manifest Berisiko Tinggi & Kill Switch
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
  - shortcut
  - diff
  - alerts
  - auto-approve
  - high-risk
  - force-stop
  - pause
  - workspace
  - sdlc
  - ssh
  - ndjson
  - antigravity-custom-agents
---

<script>
	import Callout from '#lib/components/Callout.svelte';
</script>

## Antrean Approval, Pintasan Keyboard & Desktop Alerts {#approval-queue}

Setiap panggilan mutasi `apply_edits`, cek CLI `run_checks`, atau persetujuan OAuth 2.1 akan berhenti di tab **Live Console** lengkap dengan pratinjau unified diff, status pra-cek SHA-256, dan timer hitung mundur fail-closed.

- **Desktop Alerts:** Klik **Alerts: OFF** → **Alerts: ON** di bilah atas untuk mengaktifkan notifikasi desktop native dan badge tab `(N)` setiap kali ada permintaan approval baru.
- **Pintasan Keyboard (kartu approval teratas):** Tekan `A` untuk **Approve Once**, `S` untuk **Approve for Session** (bila tersedia), atau `R` untuk **Reject** beserta catatan koreksi opsional.
- **Proses Aktif & Force-Stop:** Cek CLI yang sedang berjalan menampilkan tail log secara langsung di panel kanan lengkap dengan tombol **Force-Stop** satu klik (`WindowsJobObject` / terminasi grup proses POSIX).

## Mode Auto-Approve, Manifest Berisiko Tinggi & Kill Switch {#auto-approve-controls}

- **Auto-Approve Global (`OFF` / `Safe` / `Full`):** Biarkan `OFF` untuk kontrol manual penuh, pakai `Safe` untuk menyetujui otomatis edit kode rutin & cek standar, atau `Full` untuk otomasi penuh yang tetap diawasi Gate 2 (dilindungi Loop Breaker: `> 10` mutasi/60d atau `3` kegagalan beruntun otomatis mereset ke `OFF`).
- **Proteksi Manifest Berisiko Tinggi:** Meskipun mode `Safe` atau Session Rules aktif, perubahan pada file manifest build/keamanan (`*.csproj`, `*.props`, `*.targets`, `package.json`, `nuget.config`, `global.json`, `dotnet-tools.json`, `.antigravity-sdlc.json`) serta penghapusan file (`DELETE`) selalu tertahan di Gate 4 manual.
- **Saklar Darurat Global:** Klik **Pause All Calls** di header untuk langsung memblokir seluruh permintaan MCP masuk di Gate 1 (`HASPRA_PAUSED`) hingga dilanjutkan kembali.

## Kebijakan Workspace & SDLC Guardrail Bundle Opsional {#workspace-controls}

- Ubah mode workspace antara `AskApprove` dan `ReadOnly`, serta atur kunci tulis `ProtectedBranches` per workspace.
- Atur `AutoApproveOverride` (`FollowGlobal`, `AlwaysAsk`, `Safe`) dan kelola **Session Rules** sementara di memori melalui laci samping.
- Perbarui jalur `SdlcBundlePath` secara langsung lewat modal **Configure** (mendukung uji **Test Path**, preset `~/.gemini`, atau `SilentSkip`; memancarkan event SSE `host_updated` tanpa restart daemon). Lihat [Instalasi, Pemaketan & Self-Update](../installation-update/#optional-sdlc-setup) untuk rincian struktur folder bundel SDLC.
- Salin atau pratinjau template Gemini Web Skill bundle-agnostic yang tertanam offline (`haspra-workspace-lead.md` via `GET /admin/api/settings/gemini-skill`) langsung dari kartu **Gemini Web OAuth 2.1 Connector**.

<Callout tone="info" title="SDLC Guardrail Bundle Bersifat 100% Opsional">
Haspra tetap berjalan normal tanpa bundel SDLC (<code>SilentSkip</code>) dengan seluruh 5 gerbang keamanan inti tetap ditegakkan penuh.
</Callout>

## Mengakses :5101 di VPS Linux Jarak Jauh {#vps-ssh}

```bash
ssh -N -L 5101:127.0.0.1:5101 user@ip-vps-anda
```
