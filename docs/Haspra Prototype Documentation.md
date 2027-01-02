# Spesifikasi Prototype UI/UX: Haspra Local Admin Dashboard (`127.0.0.1:5101`)

> **Status Arsip (Migrasi Produksi):** Dokumen ini mendeskripsikan prototype awal era `v1.0.0` (single-file HTML / native ES modules tanpa build step). UI produksi Haspra `:5101` sekarang bersumber di `admin-ui/` (**Vite 6 + Svelte 5 Runes + Tailwind CSS v4 + TypeScript**) dan dikompilasi menjadi 3 aset `.gitignore`d tertanam di `src/Haspra.Host/wwwroot/` (`index.html`, `css/app.css`, `js/app.js`). Pertahankan dokumen ini hanya sebagai arsip referensi historis desain.

Prototype ini dirancang sebagai **satu file HTML mandiri (`_prototypes/haspra-dashboard-v2.html`)** yang interaktif penuh menggunakan mock event engine, sekaligus menjadi acuan implementasi UI produksi tertanam (`src/Haspra.Host/wwwroot/index.html` + modular `css/*.css` & native ES modules `js/**/*.js`) di `.NET 10` tanpa *build step* Node/Vite dan tanpa ketergantungan jaringan eksternal.

> **Referensi Arsitektur & Kontrak API:** Seluruh tipe DTO (`camelCase`), rute `/admin/api/*`, dan aturan 5 Gerbang Keamanan pada dokumen ini tersinkronisasi 1:1 dengan [Haspra Specification.md](Haspra%20Specification.md).

---

## 1. Identitas Visual & Design System

Bahasa desain dibuat bergaya *local security console* (*high-density*, bersih, fokus pada keterbacaan log, diff, dan status real-time):

* **Bahasa Default UI:** **English (`<html lang="en">`)** — seluruh teks antarmuka Admin Dashboard (header, banner alert, empty state, label form, pesan validasi, tooltip, modal konfirmasi, checkbox, dan toast) wajib menggunakan bahasa Inggris teknis yang ringkas dan konsisten.
* **Mode Warna:** Default **Dark Mode** dengan toggle instan ke **Light Mode** (disimpan di `localStorage`, mengatur `color-scheme: dark | light` untuk scrollbar & kontrol native).
* **Canvas & Surface:** Light menggunakan `slate-50` (`#f8fafc`) / `white` (`#ffffff`) dengan border `slate-200` (`#e2e8f0`); Dark menggunakan `zinc-950` (`#09090b`) / `zinc-900` (`#18181b`) dengan border `zinc-800` (`#27272a`).
* **Terminal & Diff Container:** Selalu gelap (`#09090b`, teks `#e4e4e7`, header bar `rgba(24,24,27,0.85)`) baik di Dark maupun Light Mode agar konsisten sebagai panel inspeksi teknis.
* **Palet Semantik (Ketat & Konsisten di Seluruh Komponen):**
  * **Teal (`#14b8a6` / `#2dd4bf`):** Aksen merek Haspra, tab aktif, progress bar eksekusi, dan badge `SESSION` (`Session-Approved`).
  * **Emerald (`#10b981` / `#34d399`):** Status server `Ready`, hasil validasi guardrail `PASS`, tombol `Approve Once`, dan baris penambahan diff (`+`).
  * **Amber (`#f59e0b` / `#fbbf24`):** Peringatan `Auto-Approve Active`, antrean `Waiting Approval`, countdown `10–20s`, dan status `Grace Period` rotasi token.
  * **Rose / Red (`#e11d48` / `#fb7185`):** Tombol `Force-Stop`, `Pause All Calls`, aksi `Reject`, aksi `DELETE`, status `BLOCKED`, Loop Breaker aktif, countdown `< 10s`, dan baris penghapusan diff (`-`).
  * **Sky / Slate (`#38bdf8` / `#94a3b8`):** Operasi `Read-Only` yang lewat otomatis (`ALLOWED`).
* **Tipografi & Hierarki Data:**
  * **UI Sans-Serif (`'Inter', system-ui, -apple-system, 'Segoe UI', sans-serif`):** Judul halaman (`18px semibold`), judul kartu (`14px semibold`), label kontrol (`12px medium`).
  * **Monospace (`'JetBrains Mono', 'Cascadia Code', ui-monospace, 'SFMono-Regular', Consolas, monospace`) + `font-variant-numeric: tabular-nums`:** Wajib dipakai untuk path direktori, alias workspace, endpoint (`:5100` / `:5101`), PID proses, timer countdown, baris log audit, nomor baris diff, command CLI, `BaseFileHash`, dan fingerprint hash token.
* **Brand Mark — Hinged Hasp & Staple (Opsi B — Literal Mekanis):**
  * **Filosofi Visual:** Menggambarkan *hasp* mekanis literal — pelat engsel tetap di kiri (2 pin baut vertikal) dengan lidah gerendel horizontal ujung membulat yang mengunci *staple* (lug vertikal + pin pengunci) di kanan, melambangkan gerendel lokal terkontrol antara Cloud AI dan disk proyek (bukan ikon gembok generik).
  * **Geometri Kanonik (`viewBox="0 0 24 24"`, `stroke-width="1.9"`):** Pelat engsel `rect(2, 5.5, 5.5, 13, rx=1.5)` + 2 baut `circle(4.75, 9.25|14.75, r=0.9)` + lidah hasp `M7.5 8.5h10a3.5 3.5 0 0 1 0 7h-10` + staple lugs `M16.5 5.5v3M16.5 15.5v3` + pin kunci `circle(16.5, 12, r=1.65)`. Dipakai konsisten pada header `.brand-logo`, empty state antrean approval, dan inline SVG `data:image/svg+xml` favicon.
* **Constraint Teknis Prototype (100% Offline & Strict-CSP Ready):**
  * **Zero External Runtime Dependencies:** 1 file HTML utuh berisi CSS design tokens & utility styling tersemat penuh di `<style>`, Vanilla JS ES6 di `<script>`, inline SVG `data:image/svg+xml` favicon, dan ikon inline SVG minimalis bergaya Lucide (hinged hasp, perisai, terminal, git-branch, stop-square, refresh, copy, trash, key, sun/moon).
  * **Dilarang memuat `<script src="https://...">` atau `<link href="https://...">`** (termasuk Tailwind CDN atau Google Fonts) agar prototype benar-benar **100% offline** saat dibuka via `file://` **dan** langsung lulus kebijakan strict CSP (`default-src 'self'; img-src 'self' data:; frame-ancestors 'none'`) ketika di-embed sebagai `EmbeddedResource` di `src/Haspra.Host/wwwroot/index.html`.
* **Aksesibilitas & Standar HTML Modern:**
  * Modal (`Add/Edit Workspace`, `One-Time Token Reveal`, `Immediate Revoke Confirmation`) wajib menggunakan elemen native `<dialog>` dengan dukungan `Escape`, backdrop click terkontrol, dan fokus otomatis.
  * Gunakan `aria-live="polite"` untuk Toast Stack dan `aria-live="assertive"` untuk banner `PAUSED` / `LOOP BREAKER TRIGGERED`.
  * Hormati `@media (prefers-reduced-motion: reduce)` untuk animasi denyut/transisi, serta pastikan keyboard shortcut (`A`/`S`/`R`) **nonaktif** ketika fokus berada di `<input>`/`<textarea>`/`<select>` atau saat `<dialog>` sedang terbuka.

---

## 2. Anatomi App Shell (Layout Global `100vh`)

Seluruh aplikasi mengunci tinggi layar penuh (`height: 100vh; display: flex; flex-direction: column; overflow: hidden`) agar tidak pernah terjadi *double scrollbar*, dengan 4 zona vertikal tetap:

### A. Sticky Top Header Bar (`h-14`, `shrink-0`)
* **Kiri — Identitas & Host Context:**
  * Logo mekanis **Haspra** (*Hinged Hasp & Staple* warna teal — pelat engsel 2 baut + lidah gerendel + pin staple) + nama `Haspra` + pill kecil OS & versi (`v1.0.0 · win-x64` / `linux-x64` / `osx-arm64` / `osx-x64` — dinamis sesuai host/simulator).
  * **Live Status Pill** (dot berdenyut) menampilkan status endpoint MCP `:5100`:
    * Hijau berdenyut: `MCP :5100 • Ready`
    * Amber berdenyut: `MCP :5100 • N Pending`
    * Teal berdenyut: `MCP :5100 • Executing (N)`
    * Merah statis: `MCP :5100 • PAUSED`
* **Tengah / Kanan — Kontrol Operasional Kritis:**
  * **Auto-Approve Selector:** Segmented control berlabel `Auto-Approve:` dengan 3 nilai eksplisit:
    * `OFF` (default netral saat boot).
    * `Safe` (highlight amber lembut; tooltip: *Auto-approve edit/create/overwrite & check standar; delete & CLI non-standar tetap manual*).
    * `Full` (highlight amber pekat; tooltip: *Auto-approve semua aksi yang lolos Gate 2 Hard Guardrail*).
  * **Session Rules Pill Button:** Tombol kompak `Session Rules (N)` — klik membuka **Session Rules Slide-Over Drawer** untuk melihat, menghapus satuan, atau menekan `Reset All`.
  * **Panic Button `Pause All Calls`:** Tombol outline merah (berubah solid merah berdenyut `PAUSED — Click to Resume` saat aktif) untuk langsung menolak semua panggilan MCP baru (termasuk read-only) dengan `Haspra is paused by user`.
  * **Theme Toggle:** Tombol ikon matahari/bulan untuk switch Dark ↔ Light.

### B. Conditional Alert Banners (Slide-Down di Bawah Header)
Banner ini hanya muncul ketika kondisi tertentu aktif dan tidak boleh mendorong tombol kontrol keluar layar:
1. **Amber Banner (`Auto-Approve Active`):**
   * Teks kiri: *"AUTO-APPROVE ACTIVE (`Safe` / `Full` · Global) — Gate 2 Hard Guardrails tetap dikunci."*
   * Indikator tengah (monospace `tabular-nums`): Counter mini Loop Breaker (`Mutations: 3/10 per 60s · Consecutive Failures: 0/3`).
   * Tombol kanan: `Switch to OFF`.
2. **Rose Banner (`Paused` atau `Loop Breaker Triggered`):**
   * Jika `PAUSED`: *"ALL MCP CALLS PAUSED — Gate 1 menolak seluruh panggilan tool baru (`Haspra is paused by user`)."* + tombol `Resume Calls`.
   * Jika dipicu Loop Breaker: *"LOOP BREAKER TRIGGERED: 3x gagal berturut-turut pada `dotnet test` di workspace `my-app`. Auto-Approve otomatis dimatikan ke OFF."* + tombol `Dismiss`.

### C. Navigation Bar & Prototype Simulator Strip
* **Baris Navigasi (2 Tab Utama):**
  1. **`Live Console`** — disertai counter badge amber jika Pending Approval > 0 dan dot teal jika Active Process > 0.
  2. **`Workspaces & Security`** — disertai badge jumlah workspace aktif (misal `2 active`).
* **Prototype Simulator Strip (Khusus Mode Prototype, Collapsible):**
  * Bar tipis bertanda `[PROTOTYPE SIMULATOR]` yang dapat di-collapse/expand, berisi 7 tombol pemicu skenario wajib (detail di Bagian 6) + **OS Context Toggle (`win-x64` ↔ `linux-x64`)** untuk menguji adaptasi label `Process Guard` dan `Token Storage` lintas OS.

### D. Responsive Bottom Status Bar (`min-height: 38px`, `flex-wrap`, `shrink-0`)
* **Kiri:** `Admin :<adminPort> (Localhost-Only · CSRF Protected)` *(dinamis mengikuti `host.adminPort`)* · `Guardrail: sdlc-guardrails.mjs (Linked)` · `N Workspace(s) Enabled` *(singular/plural)* · `N Audit Events`. Tiap item memakai `white-space: nowrap` agar tidak pecah di tengah frasa atau terpotong vertikal.
* **Kanan:** Mini progress indicator jika ada proses CLI berjalan + status koneksi SSE (`SSE Stream: Connected` / `Reconnecting...` / `Disconnected — click Sync` saat `EventSource.CLOSED`) menggunakan kelas semantik berkontras tinggi di Dark & Light Mode (`.status-ok`, `.status-warn`, `.status-err`, `.status-active`).
* **Polish UX & Aksesibilitas Produksi (`v1.0.0`):** Draft catatan reject & pilihan `scopeSelect` disimpan di memori (`approvalDrafts` `Map`) agar tidak hilang saat event SSE baru masuk, Session Rules Drawer menerapkan focus trap & restore focus, shortcut `A`/`S`/`R` memblokir `e.repeat`, dan `.top-header` melakukan wrap bersih pada lebar `961px–1180px`.

---

## 3. Spesifikasi Detail Tab 1: `Live Console`

Pada layar desktop lebar (`>= 1280px`), area konten dibagi menjadi **2 kolom proporsional (12 kolom, gap `16px`)** yang masing-masing dapat di-scroll mandiri (`min-height: 0; overflow-y: auto`):
* **Kolom Kiri (`7/12`):** Fokus penuh pada **Pending Approvals Queue** (ruang lebar untuk unified diff kode dan command CLI).
* **Kolom Kanan (`5/12`):** Ditumpuk vertikal berisi **Active Processes Panel** di atas dan **Live Audit Trail Terminal** mengisi sisa tinggi ke bawah (`flex: 1; min-height: 0`).
* Pada viewport `< 1280px`, kolom menumpuk rapi secara vertikal dengan scroll internal yang tetap nyaman tanpa *horizontal overflow*.

### A. Pending Approvals Queue
* **Header Section:** Judul `Pending Approvals`, counter jumlah antrean, serta hint shortcut keyboard (`A` Once · `S` Session · `R` Reject pada kartu teratas).
* **Empty State:** Kartu border putus-putus (*dashed*) dengan ikon gembok/gerendel terkunci: *"Antrean kosong. Semua tool read-only berjalan otomatis; permintaan `apply_edits` dan `run_checks` akan berhenti di sini untuk persetujuan."*
* **Struktur Kartu Approval — Varian 1: `apply_edits` (Mutasi File/Folder)**
  1. **Card Header:**
     * Badge tipe tool (`apply_edits`) + badge operasi dominan (`EDIT` biru/teal, `CREATE` emerald, `OVERWRITE` amber, atau `DELETE` **merah tebal** dengan chip `High Risk — Manual Only in Safe Mode`).
     * Identitas target: Pill workspace `my-app` + pill branch Git `fix/ui-parity`.
     * Ringkasan dampak: `2 files · +18 / -6 lines` + badge `Atomic Pre-Check OK (SHA-256)` + tombol copy diff ringkas.
     * **Countdown Timer + Progress Strip:** Sisa waktu `01:12` (dari `75s`) dengan bar tipis di tepi atas kartu yang menyusut mulus. Warna bar: Teal (`> 20s`) → Amber (`10–20s`) → Rose berkedip (`< 10s`, teks `Auto-Rejecting...`). Di bawah angka tampil indikator kecil `Heartbeat sent (10s)`.
  2. **Diff Viewer Body (Inti Kartu):**
     * Tab/daftar file collapsible untuk multi-file batch.
     * Bar metadata tiap file: path relatif, status encoding (`UTF-8 · CRLF preserved`), `baseFileHash` ringkas (`sha256:8e41...a20c`), dan jumlah hunk.
     * Area kode gelap (`bg-zinc-950`, monospace `12px`, horizontal scroll tanpa memotong baris panjang, `max-height: 320px`):
       * Dua kolom nomor baris (`old` | `new`) dengan `tabular-nums select-none`.
       * Header hunk (`@@ -106,10 +106,15 @@`) berlatar biru gelap (`rgba(12,74,110,0.45)`).
       * Baris dihapus (`-`): latar rose gelap, teks `rose-300`, border kiri merah.
       * Baris ditambah (`+`): latar emerald gelap, teks `emerald-300`, border kiri hijau.
       * Baris konteks (` `): teks `zinc-400`.
     * Untuk operasi `DELETE`, tampilkan panel peringatan merah berisi path file, ukuran file, `baseFileHash`, dan preview 10 baris pertama isi file sebelum dihapus.
  3. **Card Action Footer:**
     * Input teks 1 baris opsional: *`Catatan penolakan / arahan koreksi untuk Gemini Web (opsional)...`*
     * Baris tombol aksi (3 pilihan sesuai spesifikasi):
       * **`Approve Once`** (Solid Emerald) — mengeksekusi mutasi ini sekali saja.
       * **`Approve for Session`** (Split button / scope selector di sebelahnya) — memilih cakupan sesi (mis. `dir:src/MyApp.UI/*` di workspace `my-app`, atau seluruh edit di workspace `my-app` selama sesi ini).
       * **`Reject`** (Solid/Outline Rose) — menolak mutasi dan mengirim teks input (atau default *"Ditolak oleh user"*) balik ke Gemini Web.
* **Struktur Kartu Approval — Varian 2: `run_checks` (Eksekusi CLI)**
  1. **Card Header:** Badge `run_checks` (plus chip `verify_gate` jika preset atau chip `High Risk — Non-Standard CLI` jika di luar Safe allowlist), Workspace pill, **Guardrail Verdict Chip** (`sdlc-guardrails.mjs: PASS` berwarna hijau dengan tooltip daftar aturan yang dicek), dan Countdown Timer `75s` + heartbeat.
  2. **Command Inspection Body:**
     * Blok terminal gelap menampilkan:
       * `Executable:` `dotnet` (label `Direct ArgumentList · No Shell · Scrubbed Env`)
       * `Arguments:` `test tests/MyApp.Tests/MyApp.Tests.csproj --filter Category=Security`
       * `Working Dir:` `C:\Projects\my-app` (atau `/srv/repos/my-app` pada mode `linux-x64`)
       * `Process Guard:` `WindowsJobObject (KILL_ON_JOB_CLOSE)` (atau `Linux ProcessTree Kill` saat mode OS `linux-x64`).
  3. **Card Action Footer:** Sama dengan varian edit, dengan opsi scope **Approve for Session** spesifik ke pola command (mis. *"Allow `dotnet test` in workspace `my-app` for this session"*).
* **Struktur Kartu Approval — Varian 3: `oauth_authorize` (Opsi 1 — Persetujuan Koneksi Gemini Web OAuth 2.1)**
  1. **Card Header:** Badge `oauth_authorize` (Teal/Sky), chip peringatan **`Manual Approval Required — Never Auto-Approved`**, dan Countdown Timer `120s`.
  2. **Connection Inspection Body:** Blok gelap menampilkan `Client ID` (`haspra_client_...`), `Client` (`Gemini Web · OAuth 2.1`), `Redirect Host` (`gemini.google.com`), `Redirect URI`, `PKCE: S256 Verified`, `Scope: mcp:tools`, `Source IP`, dan `Token TTL: Access 24h · Refresh 30d (Auto-Rotate)`.
  3. **Card Action Footer:** Hanya 2 tombol aksi (**`Approve Connection`** Emerald dan **`Reject`** Rose) — tidak ada `Approve for Session`, dan tidak pernah lolos `Auto-Approve (Safe/Full)`.

### B. Active Processes Panel
* Ditempatkan di bagian atas kolom kanan, dengan tinggi kompak yang hanya membesar saat ada proses berjalan.
* Jika tidak ada proses aktif: tampil 1 baris status ramping `Active Processes (0) — Idle`.
* Jika ada proses berjalan (mendukung lebih dari 1 paralel):
  * Setiap proses ditampilkan sebagai kartu berborder teal berisi:
    * Indikator spinner + alias workspace (`my-app`) + command singkat (`dotnet test ...`).
    * Metadata monospace: `PID 14820` · `WindowsJobObject` (atau `LinuxProcessTree`) · elapsed live timer `00:18.4`.
    * Mini preview 2 baris terakhir `stdout`/`stderr` (`font-mono text-[11px] bg-zinc-950`).
    * Tombol merah tegas **`Force-Stop`** (ikon kotak stop + teks `Force-Stop`) untuk langsung membunuh seluruh pohon proses.

### C. Live Audit Trail Terminal
* Panel terminal gelap (`#09090b`, `flex: 1; min-height: 340px`) dengan gaya *Live Daemon Logs*:
* **Toolbar Terminal:**
  * Input pencarian real-time (filter berdasarkan nama tool, workspace, path file, errorCode, atau pesan).
  * Pill filter status cepat: `All`, `Allowed`, `Approved`, `Session`, `Auto`, `Rejected`, `Blocked`.
  * Toggle `Auto-Scroll` (aktif by default, otomatis pause jika user scroll manual ke atas/bawah menjauh dari puncak log terbaru) + tombol `Export JSONL` (mengunduh file `haspra-audit-YYYY-MM-DD.jsonl` valid) + tombol `Clear`.
* **Struktur Baris Log (Expandable Row):**
  * Baris ringkas (`font-mono text-xs`): `22:14:08.412` `[BLOCKED]` `[my-app]` `run_checks` `db-cli-client --action schema-drop` `2ms`
  * Warna badge status wajib dibedakan tegas:
    * `ALLOWED` (Sky) — tool read-only.
    * `APPROVED` (Emerald) — manual approve once.
    * `SESSION` (Teal) — cocok dengan `SessionRuleStore`.
    * `AUTO` (Amber) — lolos `Auto-Approve (Safe/Full)`.
    * `REJECTED` (Rose lembut) — ditolak user / timeout auto-reject.
    * `BLOCKED` (Solid Rose teks putih bold) — ditolak keras di Gate 1/2 (Pause, path escape, secret denylist, protected branch, atau `sdlc-guardrails.mjs`).
* **Detail Drawer Inline (saat baris diklik):** Membuka panel JSON/ringkasan di bawah baris berisi `requestId`, `gate`, `errorCode`, `decisionReason`, `touchedFiles`, `outputBytes` / `outputCapBytes` (`3.4 KB / 8.8 KB cap`) + `spillId` jika spilled, atau `rejectReason` user.

---

## 4. Spesifikasi Detail Tab 2: `Workspaces & Security`

Tab ini disusun dalam **2 bagian utama** yang bersih dan langsung bisa dimodifikasi tanpa restart server:

### A. Workspace Allowlist Manager
* **Header:** Judul `Workspace Allowlist`, deskripsi singkat (*"Hanya direktori terdaftar di bawah ini yang dapat diakses Gemini Web melalui alias logis"*), serta tombol primary **`+ Add Workspace`**.
* **Grid Kartu Workspace (`2 kolom` di desktop, `1 kolom` di layar sempit):**
  * **Header Kartu:** Alias tebal (`my-app`, `api-users`, `haspra`) + Switch Toggle `Enabled / Disabled` di kanan atas.
  * **Root Path:** Path lengkap monospace `break-all`.
  * **Git & Guard Status Row:**
    * Pill branch aktif saat ini (misal `branch: fix/ui-parity` warna teal; atau warna merah **`branch: main (WRITE LOCKED)`** jika sedang berada di protected branch).
    * Pill `.gitignore` aktif (misal `Nested .gitignore: 4 files · 38 rules`).
  * **Kontrol Policy Langsung:**
    * Dropdown Policy: `AskApprove` vs `ReadOnly`.
    * Override Auto-Approve (per workspace): `FollowGlobal` (`Follow Global`) / `AlwaysAsk` (`Always Ask`) / `Safe` (`Cap at Safe`) — dengan tooltip prioritas evaluasi Gate 3.
    * Chips `Protected Branches`: `main`, `master`, `production`.
  * **Footer Kartu:** Tombol `Edit` (membuka `<dialog>` Modal Form Workspace) dan tombol `Remove` (dengan konfirmasi inline `Confirm? [Yes] [Cancel]` tanpa alert browser).
* **Modal `<dialog>` Tambah / Edit Workspace:**
  * Field: `Alias` (validasi regex `^[a-z0-9][a-z0-9-]{1,31}$`, unik saat tambah, read-only saat edit), `Root Path` (validasi format path lokal, menolak UNC `\\...`, extended prefix `\\?\`, drive root mentah `C:\` atau `/`, dan NTFS ADS `:`), `Policy`, `AutoApproveOverride`, `Protected Branches` (comma-separated), dan toggle `Enabled`.
* **Panel Informasi Read-Only: Gate 2 Hard Security Boundaries**
  * Kartu statis di bawah daftar workspace yang merangkum proteksi mutlak yang tidak bisa dimatikan oleh `Auto-Approve`:
    * `Hard Secret Denylist`: `.git/**`, `.env*`, `*.key`, `*.pem`, `*.pfx`, `*.p12`, `*.jks`, `*.kdbx`, `id_rsa*`, `id_ed25519*`, `.npmrc`, `.pypirc`, `rclone.conf`, `appsettings.Secrets.json`, `secrets.dat`, `credentials.json`, `oauth_creds.json`, `google_accounts.json`.
    * `SdlcBundlePath`: Status `Linked` / `MissingScript` / `SilentSkip`, `sdlc-guardrails.mjs` (*fail-closed*), `verify-gate.mjs`.
    * `AllowedHosts (:5100)` & `Admin Protection (:5101)`: Host allowlist publik + `Localhost-Only · Host Guard · Anti-CSRF · Strict CSP`.

### B. Gemini Web OAuth 2.1 & Static Bearer Token Panel
Tab `Workspaces & Security` menampilkan dua kartu kredensial terpisah yang jelas fungsinya (seluruh label/teks UI dalam bahasa Inggris):

1. **Gemini Web OAuth 2.1 Connector Card (Primary — Sesuai Modal *Connect to an MCP server*):**
   * Menampilkan `MCP Server URL` (dengan tombol `Copy`), `OAuth Client ID` (`haspra_client_...`, dengan tombol `Copy`), `Client Secret Fingerprint` (`sha256:...`), `Token Policy: Access 24h · Refresh 30d (Auto-Rotate)`, `Consent Flow: Local Dashboard Approval (:5101)`, dan `Active OAuth Sessions: N`.
   * **Indikator Grace Period Client Secret:** Muncul jika rotasi memakai `10m Grace Period` + tombol `Revoke Previous Now`.
   * **Tombol Aksi:**
     1. **`Rotate Client Secret (10m Grace)`** (Primary Teal) — membuka **One-Time OAuth Secret Reveal `<dialog>`** yang menampilkan tepat 3 field sesuai form Gemini Web (`MCP Server URL`, `Client ID`, `Client secret`) + tombol copy masing-masing + checkbox konfirmasi wajib *"I have copied these credentials"*.
     2. **`Immediate Revoke Secret`** (Outline/Danger Rose) — konfirmasi `<dialog>`, langsung menghanguskan client secret lama.
     3. **`Revoke OAuth Sessions`** (Danger Rose) — menghanguskan seluruh `access_token` (24h) & `refresh_token` (30d) aktif seketika.

2. **Static Bearer Token (PAT — CLI / Cursor / Antigravity / `curl`) Card:**
   * Menampilkan `Active Token Fingerprint` (`sha256:9f84a2...c71e`), `Storage: Windows DPAPI (CurrentUser)` / `Linux File Mode 0600`, `Created`, `Last Used`, dan live **Grace Period** countdown + **`Revoke Previous Now`**.
   * **Tombol Aksi Rotasi:** **`Rotate Token (10m Grace Period)`** dan **`Immediate Revoke & Rotate`** → membuka **One-Time Token Reveal `<dialog>`** (`haspra_live_<43-char>`, snippet `Authorization: Bearer ...`, checkbox wajib sebelum `Close`).

---

## 5. Komponen Overlay: Session Rules Drawer & Toast

* **Session Rules Slide-Over Drawer:**
  * Terbuka saat klik badge `Session Rules (N)` di header (bisa ditutup via tombol `×`, klik backdrop, atau `Escape`).
  * Menjelaskan: *"Aturan ini hanya hidup di memori selama sesi runtime Haspra berjalan dan otomatis hilang saat restart."*
  * Daftar tiap aturan menampilkan: Badge tool (`apply_edits` / `run_checks`), workspace alias (`my-app`), pola yang diizinkan (`dir:src/MyApp.UI/*` atau `cmd:dotnet test`), waktu dibuat, jumlah kali terpakai (`Hit: 4x`), dan tombol hapus satuan (`×`).
  * Footer drawer: Tombol merah outline **`Reset All Session Rules`**.
* **Toast Stack (Pojok Kanan Bawah, `aria-live="polite"`):**
  * Muncul otomatis selama 4 detik untuk konfirmasi aksi (`Edit applied atomically to 2 files`, `Process PID 14820 killed via WindowsJobObject`, `Token rotated with 10m grace period`, `Auto-Approve disabled by Loop Breaker`, dll.).

---

## 6. Skenario Interaktif Wajib pada Prototype (Mock Engine)

Agar prototype HTML ini benar-benar bisa diuji rasa pemakaiannya (*interactive walkthrough*), file prototype menyertakan **Simulator Toolbar** dengan **8 tombol pemicu skenario wajib** + **1 OS Switcher**:

| Kontrol Simulator | Efek yang Harus Terjadi di UI Prototype |
| :--- | :--- |
| **1. `+ Read-Only Burst`** | Menjalankan simulasi 3 panggilan beruntun (`batch_search` → `quick_outline` → `read_slices` dengan satu respons spill metadata) langsung masuk ke **Live Audit Trail** berstatus `ALLOWED` tanpa memunculkan kartu approval (atau `BLOCKED` jika `Pause All Calls` sedang ON!). |
| **2. `+ Queue Edit Diff`** | Mengirim permintaan `apply_edits` realistis (2 file dengan unified diff berwarna, encoding, `BaseFileHash`) ke **Pending Approvals** lengkap dengan timer countdown `75s` dan *heartbeat* tiap `10s`. Jika `Session Rule` cocok atau `Auto-Approve (Safe/Full)` menyala (dan override workspace mengizinkan), otomatis lolos ke Audit Trail sebagai `SESSION` / `AUTO`. |
| **3. `+ Queue CLI Check`** | Mengirim permintaan `run_checks` (`dotnet test ...` dengan `sdlc-guardrails.mjs: PASS`) ke **Pending Approvals**. Saat di-approve (atau lolos Session/Auto), langsung masuk ke panel **Active Processes** dengan live elapsed timer dan stream log palsu selama ~15 detik — sehingga tombol **`Force-Stop`** bisa diuji langsung. |
| **4. `+ Queue Delete File`** | Mengirim permintaan `apply_edits` dengan aksi `DELETE` (`src/Legacy/OldHelper.cs`, preview 10 baris + size + hash). Membuktikan bahwa saat `Auto-Approve (Safe)` menyala, aksi `DELETE` **tetap masuk manual approval** (hanya auto-approve jika mode `Full`). |
| **5. `+ Trigger Guardrail Block`** | Mengirim skenario terlarang bergilir/simultan (`sqlcmd -S localhost`, `git push --force origin main`, path traversal `../../.env`, dan mutasi ke workspace pada protected branch `main`). Wajib langsung ditolak oleh Gate 2 (`BLOCKED` merah di Audit Trail) **bahkan saat `Auto-Approve (Full)` aktif**. |
| **6. `+ Trigger Loop Breaker`** | Mensimulasikan 3x gagal berturut-turut pada `dotnet test` saat `Auto-Approve` sedang ON (jika sedang OFF, otomatis menyalakan `Safe` dulu agar demonstrasi terlihat jelas). UI wajib otomatis mengubah `Auto-Approve` kembali ke `OFF`, memunculkan **Rose Loop Breaker Banner**, dan melempar request berikutnya ke antrean manual. |
| **7. `+ OAuth Connect`** | Mensimulasikan klik **Next** pada modal *Connect to an MCP server* Gemini Web (`GET /oauth/authorize`). Memunculkan kartu **`oauth_authorize`** di Pending Approvals (countdown `120s`, **tetap manual meski `Auto-Approve (Full)` ON**). Saat **`Approve Connection`** diklik, menambah `Active OAuth Sessions` dan mencatat `APPROVED` di Audit Trail. |
| **8. `Fast-Forward Timer (5s)`** | Mempercepat sisa waktu kartu approval teratas menjadi `5s` agar penguji bisa melihat transisi warna timer ke merah berkedip (`Auto-Rejecting...`) dan proses **Auto-Reject** (`APPROVAL_TIMEOUT`) otomatis masuk ke Audit Trail tanpa menunggu 75/120 detik. |
| **Toggle `OS: win-x64 / linux-x64`** | Mengubah konteks OS simulasi secara live (`WindowsJobObject` + `Windows DPAPI` + path `C:\Projects\...` ↔ `LinuxProcessTree` + `Linux File Mode 0600` + path `/srv/repos/...`). |

---

## 7. Arsitektur State JS agar Siap Dipakai Ulang di `.NET 10` (Zero Rework)

Struktur JavaScript di dalam file HTML prototype memisahkan **lapisan transport (`HaspraClient`)** dari **lapisan render UI**, dan menggunakan nama field JSON (`camelCase`) serta tipe event yang **1:1 identik** dengan kontrak API di [Haspra Specification.md](Haspra%20Specification.md):

### Canonical SSE Event Types (`GET /admin/api/stream`)
* `snapshot` — full initial/reconnected state (identik dengan `GET /admin/api/state`)
* `pending_approval` — menambah/memperbarui kartu di `state.pendingApprovals`
* `approval_heartbeat` — memperbarui `lastHeartbeatUtc` kartu approval aktif tiap 10 detik
* `approval_resolved` — menghapus kartu dari antrean & memicu toast konfirmasi
* `process_state` — update daftar `state.activeProcesses` (`running` / `exited` / `killed`) + `tailLines`
* `audit_entry` — prepend baris baru ke `state.auditLogs`
* `mode_changed` — sinkronisasi `autoApproveMode`, `isPaused`, dan status `loopBreaker`
* `session_rules_updated` — sinkronisasi `state.sessionRules`
* `workspaces_updated` — sinkronisasi `state.workspaces`
* `token_status_changed` — sinkronisasi `state.tokenStatus` (termasuk countdown `previousExpiresUtc`)

### Transport Abstraction Interface (`HaspraClient`)
* **`getState()`** → `GET /admin/api/state` (`BootstrapStateDto`, maks. 200 entri `auditLogs` terbaru + `hardGuardrails` + `host.allowedHosts`)
* **`subscribe(onEvent)`** → `new EventSource('/admin/api/stream')`
* **`resolveApproval(id, { decision, sessionScope, reason })`** → `POST /admin/api/approvals/{id}/resolve`
* **`deleteSessionRule(id)` / `resetSessionRules()`** → `DELETE /admin/api/session-rules/{id}` / `DELETE /admin/api/session-rules`
* **`setAutoApprove({ mode })`** → `POST /admin/api/controls/auto-approve` (override per workspace dikelola via `updateWorkspace`)
* **`setPaused(paused)`** → `POST /admin/api/controls/pause`
* **`dismissLoopBreaker()`** → `POST /admin/api/controls/loop-breaker/dismiss`
* **`killProcess(pid)`** → `POST /admin/api/processes/{pid}/kill`
* **`createWorkspace(dto)` / `updateWorkspace(alias, dto)` / `deleteWorkspace(alias)`** → `POST/PUT/DELETE /admin/api/workspaces[/{alias}]`
* **`rotateOAuthSecret(mode)` / `revokePreviousOAuthSecret()` / `revokeOAuthSessions()`** → `POST /admin/api/security/oauth/rotate-secret`, `/revoke-previous-secret`, & `/revoke-sessions`
* **`rotateToken(mode)` / `revokePreviousToken()`** → `POST /admin/api/security/token/rotate` & `/revoke-previous`
* **`exportAuditJsonl()`** → `GET /admin/api/audit/export` (atau client-side Blob `.jsonl` di mode mock)

Di prototype, objek `MockHaspraClient` mengimplementasikan seluruh kontrak di atas terhadap state in-memory + mock timer/process runner berdasarkan `<meta name="haspra-mode" content="mock" />`. Pada implementasi produksi (`admin-ui/` berbasis Vite 6 + Svelte 5 Runes + Tailwind CSS v4 yang dikompilasi ke 3 aset embedded `.gitignore`d: `src/Haspra.Host/wwwroot/index.html`, `css/app.css`, dan `js/app.js`, dilayani via allowlist `/admin/assets/{**assetPath}`), `MockHaspraClient` dan Simulator Strip dihapus total, lalu server `.NET 10` menyuntikkan 3 placeholder (`haspra-mode="live"`, `haspra-csrf="<boot-nonce>"`, dan `<script type="module" src="/admin/assets/js/app.js" nonce="<boot-nonce>"></script>`) ke `index.html` di memori.

---

## 8. Acceptance Criteria Kualitas Prototype

Prototype HTML dinyatakan siap dipakai sebagai acuan final implementasi Fase 3 `Haspra.Host` apabila memenuhi seluruh poin berikut:

1. **Zero Build, 100% Offline, English-Default & Strict-CSP Ready:** Berjalan mulus hanya dengan double-click file `_prototypes/haspra-dashboard-v2.html` di browser tanpa koneksi internet (zero `<script src="http...">` dan zero `<link href="http...">`), zero error konsol JS, seluruh copy antarmuka dalam bahasa Inggris (`<html lang="en">`), layout rapi pada `1280×720`, `1440×900`, `1920×1080`, dan tetap terbaca baik pada `< 1024px`.
2. **Alur Approval Tidak Bisa Salah Klik & Aksesibel:** Tombol `Approve Once`, `Approve for Session`, dan `Reject` memiliki hierarki visual jelas, mendukung keyboard shortcut (`A`/`S`/`R` nonaktif saat fokus input atau modal terbuka), modal memakai `<dialog>`, dan tombol destruktif (`DELETE`, `Force-Stop`, `Immediate Revoke`) punya pengaman visual merah mencolok.
3. **Semua Kontrak Keamanan Terlihat Nyata:** Penguji bisa membuktikan langsung melalui simulator bahwa `Pause All Calls` (termasuk memblokir read-only), `Auto-Approve Safe vs Full`, `Workspace AutoApproveOverride`, `Session Rules`, `Gate 2 Guardrail Block`, `Loop Breaker`, `Force-Stop`, `Timeout Auto-Reject`, `OS Switch`, dan `One-Time Token Reveal` + `Revoke Previous Now` semuanya berfungsi interaktif.
4. **Keterbacaan Diff & Audit Tinggi:** Unified diff menampilkan nomor baris sejajar (`tabular-nums`), `BaseFileHash`, horizontal scroll tanpa memotong baris panjang, dan Live Audit Trail tetap lancar saat menampung ratusan baris log dengan filter status, pencarian instan, inline JSON drawer, dan `Export JSONL`.
5. **Paritas Kontrak 1:1:** Seluruh tipe event SSE, nama properti DTO `camelCase`, dan method `HaspraClient` cocok 1:1 dengan [Haspra Specification.md](Haspra%20Specification.md).
