---
slug: mcp-clients
group: ops-clients
title: Menghubungkan Klien MCP (Gemini Web & Static PAT)
lead: Hubungkan Gemini Web melalui OAuth 2.1 + PKCE dengan persetujuan lokal, atau konfigurasi klien CLI/IDE memakai Static Bearer PAT.
headings:
  - id: gemini-oauth
    text: Gemini Web (Remote MCP + OAuth 2.1)
    level: 2
  - id: gemini-skill
    text: Mengaktifkan Alur SDLC di Gemini Web (Skill Disarankan)
    level: 2
  - id: static-pat
    text: CLI, Cursor & Antigravity (Static Bearer PAT)
    level: 2
  - id: pairing-with-vaultra
    text: Memasangkan Haspra dengan Vaultra MCP (Memori Lintas Sesi)
    level: 2
  - id: pairing-with-muara
    text: Memasangkan Haspra dengan Muara Gateway (Proxy MCP Terpadu)
    level: 2
  - id: rotate-pat
    text: Rotasi Static PAT Secara Aman
    level: 2
keywords:
  - gemini
  - oauth
  - pkce
  - skill
  - sdlc
  - catalog
  - pat
  - bearer
  - cursor
  - antigravity
  - rotasi token
  - klien mcp
---

## Gemini Web (Remote MCP + OAuth 2.1) {#gemini-oauth}

- Masukkan URL Remote MCP Server: `https://haspra.example.com/mcp`
- Isi **OAuth Client ID** dan **OAuth Client Secret** yang dicetak oleh `haspra setup`.
- Setujui prompt consent OAuth (batas waktu 120 detik) di `http://127.0.0.1:5101` untuk menerbitkan token `haspra_at_*`.

## Mengaktifkan Alur SDLC di Gemini Web (Skill Disarankan) {#gemini-skill}

Haspra memisahkan **Hard Guardrail** dan **Soft Orchestration** sehingga Anda tidak terkunci pada satu framework SDLC tertentu:

- **Hard Guardrail (Otomatis di Gate 2):** Pada mode Built-In SDLC Pack (`haspra guardrail-check` + `verify_gate` C# native) atau saat `SdlcBundlePath` kustom tertaut, aturan DB-First, kunci protected branch, dan `run_checks(preset: "verify_gate")` berjalan otomatis di daemon lokal Anda.
- **Soft Orchestration (Skill Bundle-Agnostic):** Haspra mengirim `ServerInstructions` yang bundle-agnostic saat MCP `initialize` serta menyertakan template skill offline (`haspra-workspace-lead.md`) agar setiap chat baru otomatis menjalankan discovery workspace secara aman:
  1. Buka `http://127.0.0.1:5101` → **Workspaces & Security** → **Gemini Web OAuth 2.1 Connector**.
  2. Klik **Copy Skill** (atau **Preview**) lalu tempel Markdown-nya ke **Gemini Web → Skills**.
  3. Pada setiap prompt `@Haspra`, Gemini Web memanggil `list_workspaces` dan `load_sdlc_context(category: "catalog")` — otomatis beradaptasi ke `SilentSkip` (`AGENTS.md`/`README.md` repo), folder SDLC kustom Anda sendiri, maupun repo pendamping tanpa hardcode nama file.

```text
@Haspra analisa workspace my-app dan buatkan rencana penambahan rate limiting di endpoint login.
@Haspra perbaiki unit test yang gagal di workspace my-app lalu verifikasi lewat run_checks.
```

## CLI, Cursor & Antigravity (Static Bearer PAT) {#static-pat}

Untuk klien HTTP Cursor / Claude gunakan `"url"`; untuk Antigravity IDE (`~/.gemini/antigravity/mcp_config.json`) gunakan `"serverUrl"` (ditulis otomatis oleh `haspra clients sync --targets antigravity --with-mcp-config`):

```json
{
  "mcpServers": {
    "haspra": {
      "serverUrl": "https://haspra.example.com/mcp",
      "headers": {
        "Authorization": "Bearer haspra_live_your_token_here"
      }
    }
  }
}
```

## Memasangkan Haspra dengan Vaultra MCP (Memori Lintas Sesi) {#pairing-with-vaultra}

Pasangkan **Haspra** (eksekusi workspace lokal & 5-Gate security) dengan **[Vaultra MCP](https://kevinap29.github.io/vaultra/)** (memori persisten lintas sesi untuk blueprint, keputusan arsitektur, dan pattern) dalam satu konfigurasi klien. Pertahankan nama key `"vaultra"` agar Built-In SDLC Pack Haspra (`team-lead` & `TEAM_LEAD_OPTIONAL_GATES`) otomatis mendeteksinya di Phase 0 (`memory_search`) dan Phase 5 (`memory_store`):

```json
{
  "mcpServers": {
    "haspra": {
      "serverUrl": "http://127.0.0.1:5100/mcp",
      "headers": {
        "Authorization": "Bearer <PAT_HASPRA_ANDA>"
      }
    },
    "vaultra": {
      "serverUrl": "https://vaultra.example.com/mcp",
      "headers": {
        "Authorization": "Bearer <PAT_VAULTRA_ANDA>"
      }
    }
  }
}
```

`haspra clients sync --with-mcp-config` hanya melakukan merge pada blok `mcpServers.haspra` tanpa menyentuh konfigurasi `vaultra` Anda. Kedua server juga saling meredaksi prefix token masing-masing (`haspra_*`, `vlt_*`, dan `mur_*`) secara otomatis.

## Memasangkan Haspra dengan Muara Gateway (Proxy MCP Terpadu) {#pairing-with-muara}

Haspra berjalan native sebagai upstream Streamable HTTP di balik **[Muara Gateway](https://github.com/kevinap29/muara)** (`Stateless = true`, autentikasi PAT Bearer). Saat merutekan Haspra melalui Muara, terapkan dua pengaturan operasional berikut:

- **Naikkan `CallTimeoutSec` Upstream Muara di Atas Timeout Gate 4:** Bawaan `ApprovalTimeoutSeconds` Haspra adalah `75` detik, sedangkan bawaan `CallTimeoutSec` Muara adalah `60` detik. Di Admin UI Muara, naikkan `CallTimeoutSec` untuk upstream Haspra ke `180` detik (atau lebih) agar `apply_edits` dan `run_checks` tidak terkena `UPSTREAM_TIMEOUT` saat menunggu klik **Approve** di `:5101`.
- **Mode Bridge Docker Compose (`AllowedHosts`):** Jika Muara berjalan di mode bridge Docker Compose dan memanggil `http://host.docker.internal:5100/mcp`, tambahkan `host.docker.internal` ke `AllowedHosts` pada `config.json` Haspra (bawaan hanya `127.0.0.1` dan `localhost`).

`OutputRedactor` Haspra secara otomatis meredaksi prefix token `mur_{live,at,rt,sec,code,sess,poll}_*` milik Muara, dan Built-In SDLC Pack mendeteksi tool pendamping (Vaultra, GitHub Read-Only, Svelte, Context7, Microsoft Learn Docs) lewat Muara tanpa salah Silent Skip.

## Rotasi Static PAT Secara Aman {#rotate-pat}

```bash
haspra token rotate --mode grace_10m
haspra token rotate --mode revoke_now
```
