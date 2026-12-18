---
slug: mcp-clients
group: ops-clients
title: Menghubungkan Klien MCP (Gemini Web & Static PAT)
lead: Hubungkan Gemini Web melalui OAuth 2.1 + PKCE dengan persetujuan lokal, atau konfigurasi klien CLI/IDE memakai Static Bearer PAT.
headings:
  - id: gemini-oauth
    text: Gemini Web (Remote MCP + OAuth 2.1)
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
