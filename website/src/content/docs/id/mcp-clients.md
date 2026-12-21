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

- **Hard Guardrail (Otomatis di Gate 2):** Saat `SdlcBundlePath` tertaut, `sdlc-guardrails.mjs`, kunci protected branch, dan `run_checks(preset: "verify_gate")` berjalan otomatis di daemon lokal Anda.
- **Soft Orchestration (Skill Bundle-Agnostic):** Haspra mengirim `ServerInstructions` yang bundle-agnostic saat MCP `initialize` serta menyertakan template skill offline (`haspra-workspace-lead.md`) agar setiap chat baru otomatis menjalankan discovery workspace secara aman:
  1. Buka `http://127.0.0.1:5101` → **Workspaces & Security** → **Gemini Web OAuth 2.1 Connector**.
  2. Klik **Copy Skill** (atau **Preview**) lalu tempel Markdown-nya ke **Gemini Web → Skills**.
  3. Pada setiap prompt `@Haspra`, Gemini Web memanggil `list_workspaces` dan `load_sdlc_context(category: "catalog")` — otomatis beradaptasi ke `SilentSkip` (`AGENTS.md`/`README.md` repo), folder SDLC kustom Anda sendiri, maupun repo pendamping tanpa hardcode nama file.

```text
@Haspra analisa workspace my-app dan buatkan rencana penambahan rate limiting di endpoint login.
@Haspra perbaiki unit test yang gagal di workspace my-app lalu verifikasi lewat run_checks.
```

## CLI, Cursor & Antigravity (Static Bearer PAT) {#static-pat}

```json
{
  "mcpServers": {
    "haspra": {
      "url": "https://haspra.example.com/mcp",
      "headers": {
        "Authorization": "Bearer haspra_live_your_token_here"
      }
    }
  }
}
```

## Rotasi Static PAT Secara Aman {#rotate-pat}

```bash
haspra token rotate --mode grace_10m
haspra token rotate --mode revoke_now
```
