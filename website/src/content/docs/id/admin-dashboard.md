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
- **Badge Anti-Slop Pra-Disk:** Sebelum penulisan ke disk, `AtomicEditEngine.PrepareAsync` memindai baris tambahan di memori (dengan snippet ter-redaksi) dan menampilkan temuan `ERROR` (`chat-leftover`, `truncation-placeholder`, `broken-empty-link`, `local-file-uri`) maupun `WARNING` langsung di kartu approval tanpa `{@html}`.
- **Telemetri Token Savings (30d) (`GET /admin/api/telemetry`):** Didukung SQLite skema v2 (`raw_bytes` vs `returned_bytes`), kartu SSE live **Token Savings** melacak jumlah panggilan, jumlah spill, byte yang dihemat, dan estimasi penghematan token pada seluruh tool ber-budget 8,8 KB.

## Mode Auto-Approve, Manifest Berisiko Tinggi & Kill Switch {#auto-approve-controls}

- **Auto-Approve Global (`OFF` / `Safe` / `Full`):** Biarkan `OFF` untuk kontrol manual penuh, pakai `Safe` untuk menyetujui otomatis edit kode rutin & cek standar, atau `Full` untuk otomasi penuh yang tetap diawasi Gate 2 (dengan **hitung mundur Auto-OFF TTL** live default `30m`, serta Loop Breaker: `> 10` mutasi/60d atau `3` kegagalan beruntun otomatis mereset ke `OFF` dan menghapus Session Rules aktif).
- **Proteksi Manifest Berisiko Tinggi & Anti-Slop:** Meskipun mode `Safe` atau Session Rules aktif, perubahan pada file manifest build/keamanan (`*.csproj`, `*.props`, `*.targets`, `package.json`, `nuget.config`, `global.json`, `dotnet-tools.json`, `.antigravity-sdlc.json`), penghapusan file (`DELETE`), serta diff yang memicu cacat objektif Anti-Slop `ERROR` selalu tertahan di Gate 4 manual.
- **Saklar Darurat Global:** Klik **Pause All Calls** di header untuk langsung memblokir seluruh permintaan MCP masuk di Gate 1 (`HASPRA_PAUSED`) hingga dilanjutkan kembali.

## Kebijakan Workspace & SDLC Guardrail Bundle Opsional {#workspace-controls}

- Ubah mode workspace antara `AskApprove` dan `ReadOnly`, serta atur kunci tulis `ProtectedBranches` per workspace.
- Atur `AutoApproveOverride` (`FollowGlobal`, `AlwaysAsk`, `Safe`) dan kelola **Session Rules** sementara di memori (lengkap dengan badge sisa TTL live, default `60m`) melalui laci samping.
- Ubah mode SDLC secara langsung lewat modal **Configure** antara **Built-In Pack** (11 agen, 4 aturan, 5 skill, bebas Node.js), **Custom Path** (dengan uji **Test Path**), dan **SilentSkip** (memancarkan event SSE `host_updated` tanpa restart daemon; pengguna lama `v1.0.x` juga mendapat banner migrasi 1-klik Opsi 1A). Lihat [Instalasi, Pemaketan & Self-Update](../installation-update/#optional-sdlc-setup) untuk rincian paket SDLC.
- Salin atau pratinjau template Gemini Web Skill bundle-agnostic yang tertanam offline (`haspra-workspace-lead.md` via `GET /admin/api/settings/gemini-skill`) langsung dari kartu **Gemini Web OAuth 2.1 Connector**.

<Callout tone="info" title="SDLC Guardrail Bundle Bersifat 100% Opsional">
Haspra tetap berjalan normal tanpa bundel SDLC (<code>SilentSkip</code>) dengan seluruh 5 gerbang keamanan inti tetap ditegakkan penuh.
</Callout>

## Mengakses :5101 di VPS Linux Jarak Jauh {#vps-ssh}

```bash
ssh -N -L 5101:127.0.0.1:5101 user@ip-vps-anda
```
