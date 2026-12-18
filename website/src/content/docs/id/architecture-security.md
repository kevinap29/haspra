---
slug: architecture-security
group: arch-sec
title: Arsitektur Dual-Port & 5 Gerbang Keamanan
lead: Cara Haspra mengisolasi trafik MCP publik di :5100 dari kontrol admin loopback-only di :5101 serta menegakkan 5 gerbang keamanan berurutan.
headings:
  - id: dual-port
    text: Isolasi Dual-Port Kestrel
    level: 2
  - id: five-gates
    text: 5 Gerbang Keamanan Berurutan
    level: 2
keywords:
  - arsitektur
  - dual-port
  - kestrel
  - gate 1
  - gate 2
  - gate 3
  - gate 4
  - gate 5
  - keamanan
  - csrf
  - csp
  - toctou
  - wal
  - symlink
  - loop breaker
---

## Isolasi Dual-Port Kestrel {#dual-port}

Kestrel menjalankan dua listener terpisah di dalam satu proses daemon:

- **`:5100` (MCP Publik & OAuth 2.1):** Hanya mengizinkan `/mcp`, `/healthz`, `/.well-known/oauth-*`, dan `/oauth/*`. Memvalidasi `AllowedHosts`, `Origin`, batas payload 2 MiB, serta rate-limit `429`. Rute `/admin/*` selalu mengembalikan `404`.
- **`127.0.0.1:5101` (Konsol Admin):** Wajib header `Host` loopback, nol CORS, pemeriksaan `Sec-Fetch-Site`, nonce `X-Haspra-Csrf` 256-bit per-boot, dan CSP ketat.

## 5 Gerbang Keamanan Berurutan {#five-gates}

| Gerbang | Fokus Penegakan | Kontrol Utama |
| :--- | :--- | :--- |
| **Gate 1** | Autentikasi | `FixedTimeEquals` untuk `haspra_at_*` & `haspra_live_*`, saklar global Pause All Calls |
| **Gate 2** | Penjaga Mutlak | Path kanonikal, blokir symlink/ADS/8.3, kunci `.git/**`, Hard Secret Denylist, `sdlc-guardrails.mjs` |
| **Gate 3** | Kebijakan & Loop Breaker | `AskApprove`/`ReadOnly`, `AutoApproveOverride`, Session Rules, pemutus `>10` mutasi/60d |
| **Gate 4** | Persetujuan Lokal | Pratinjau unified diff, pra-cek SHA-256, batas waktu 75d (120d OAuth), heartbeat 10d |
| **Gate 5** | Eksekusi & Audit | Penulisan atomik anti-TOCTOU + rollback, `WindowsJobObject`/Force-Stop, Output Redactor, SQLite WAL |
