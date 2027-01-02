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
  - id: secret-storage-hardening
    text: Proteksi Rahasia OS & Penguatan Preset
    level: 2
  - id: mcp-supervision
    text: Supervisi MCP Google Gemini Web & Penggunaan Bertanggung Jawab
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
  - dpapi
  - unix 0600
  - no-custom-commands
  - gemini web
  - supervisi
  - alwaysask
  - session rule ttl
---

## Isolasi Dual-Port Kestrel {#dual-port}

Kestrel menjalankan dua listener terpisah di dalam satu proses daemon:

- **`:5100` (MCP Publik & OAuth 2.1):** Hanya mengizinkan `/mcp`, `/healthz`, `/.well-known/oauth-*`, dan `/oauth/*`. Memvalidasi `AllowedHosts`, `Origin`, CSP consent OAuth ketat (`base-uri 'self'; form-action 'self'; frame-ancestors 'none'`), batas payload 2 MiB, serta rate-limit `429`. Rute `/admin/*` selalu mengembalikan `404`.
- **`127.0.0.1:5101` (Konsol Admin):** Wajib header `Host` loopback, nol CORS, pemeriksaan `Sec-Fetch-Site`, nonce `X-Haspra-Csrf` 256-bit per-boot, dan CSP ketat.

## 5 Gerbang Keamanan Berurutan {#five-gates}

| Gerbang | Fokus Penegakan | Kontrol Utama |
| :--- | :--- | :--- |
| **Gate 1** | Autentikasi | `FixedTimeEquals` untuk `haspra_at_*` & `haspra_live_*`, saklar global Pause All Calls |
| **Gate 2** | Penjaga Mutlak | Path kanonikal, blokir symlink/ADS/8.3, kunci `.git/**`, Hard Secret Denylist, `BuiltInSdlcGuardrailEvaluator` C# native (`haspra guardrail-check`) atau `sdlc-guardrails.mjs` kustom |
| **Gate 3** | Kebijakan & Loop Breaker | `AskApprove`/`ReadOnly`, kunci mutlak `AlwaysAsk`, Session Rules ber-TTL (`60m`), tahan manifest berisiko tinggi & cacat Anti-Slop `ERROR` pra-disk, pemutus `>10` mutasi/60d (auto-clear Session Rules), auto-OFF TTL mode `Full` (`30m`) |
| **Gate 4** | Persetujuan Lokal | Pratinjau unified diff, pra-cek SHA-256, badge temuan Anti-Slop pra-disk, batas waktu 75d (120d OAuth), heartbeat 10d |
| **Gate 5** | Eksekusi & Audit | Penulisan atomik anti-TOCTOU + rollback, `WindowsJobObject`/Force-Stop, `OutputRedactor` (`haspra_*`, Vaultra `vlt_*`, Muara `mur_*`, Bearer & PEM key), SQLite WAL v2 |

## Proteksi Rahasia OS & Penguatan Preset {#secret-storage-hardening}

- **Penyimpanan Rahasia Terproteksi per OS (`secrets.dat`):** Di Windows, OAuth client secret dan Static PAT dienkripsi memakai **Windows DPAPI** (`CurrentUser`). Di Linux dan macOS, `UnixFileModeSecretProtector` membuat direktori dengan mode `0700` dan menulis `secrets.dat` secara atomik dengan `UnixCreateMode = 0600` beserta verifikasi izin fail-closed (menutup celah *umask race*).
- **Penguatan Preset `verify_gate`:** Saat `run_checks(preset: "verify_gate")` menjalankan `scripts/verify-gate.mjs` atau runner C# native bawaan, Haspra otomatis menegakkan `--no-custom-commands` agar file `.antigravity-sdlc.json` di repositori target tidak dapat menyuntikkan perintah verifikasi arbitrer pada sesi MCP jarak jauh.
- **Proteksi Manifest Berisiko Tinggi & Anti-Slop Pra-Disk:** Gate 3 mengecualikan `.antigravity-sdlc.json` bersama manifest build/paket (`*.csproj`, `package.json`, `nuget.config`, dll.) serta diff `apply_edits` yang mengandung cacat objektif Anti-Slop `ERROR` (`chat-leftover`, `truncation-placeholder`, `broken-empty-link`, `local-file-uri`) dari jalur cepat `Auto-Approve (Safe)` dan Session Rules sehingga selalu mewajibkan persetujuan manual di Gate 4.

## Supervisi MCP Google Gemini Web & Penggunaan Bertanggung Jawab {#mcp-supervision}

- **Selaras Protokol Resmi:** Haspra terhubung ke **Google Gemini Web** secara eksklusif melalui endpoint resmi **Remote MCP + OAuth 2.1 (`Connected Apps`)**. Haspra **tidak pernah** mengekstrak cookie/sesi browser, melakukan binary/ASAR patching pada IDE, maupun melakukan *multi-account pooling*.
- **Batasan Operasional Human-in-the-Loop:** Haspra dirancang khusus untuk **sesi interaktif pengguna tunggal (*single-user*)** yang diawasi langsung oleh developer (bukan untuk otomasi bot atau *headless browser* di atas antarmuka Gemini Web).
- **Isolasi Repositori Tidak Tepercaya:** Saat menginspeksi repositori pihak ketiga, gunakan mode Global Auto-Approve **`OFF`** atau **`Safe`** serta isolasi workspace sensitif dengan **`ReadOnly`** atau **`AlwaysAsk`**. Mulai `v1.1.1`, **`AlwaysAsk`** bekerja sebagai kunci absolut yang menonaktifkan dan menghapus Session Rules workspace, Session Rules `run_checks` menegakkan paritas penuh terhadap allowlist `Safe`, Session Rules otomatis kedaluwarsa (`SessionRuleTtlMinutes`, default `60m`) dan langsung dibersihkan saat Loop Breaker trip, serta mode Global **`Full`** otomatis turun ke **`OFF`** setelah `AutoApproveFullTtlMinutes` (default `30m`).
