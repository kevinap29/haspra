---
slug: mcp-clients
group: ops-clients
title: Connecting MCP Clients (Gemini Web & Static PAT)
lead: Connect Gemini Web via OAuth 2.1 + PKCE with local consent, or configure CLI/IDE clients with a Static Bearer PAT.
headings:
  - id: gemini-oauth
    text: Gemini Web (Remote MCP + OAuth 2.1)
    level: 2
  - id: static-pat
    text: CLI, Cursor & Antigravity (Static Bearer PAT)
    level: 2
  - id: rotate-pat
    text: Rotating Static PAT Safely
    level: 2
keywords:
  - gemini
  - oauth
  - pkce
  - pat
  - bearer
  - cursor
  - antigravity
  - token rotate
  - mcp clients
---

## Gemini Web (Remote MCP + OAuth 2.1) {#gemini-oauth}

- Add Remote MCP Server URL: `https://haspra.example.com/mcp`
- Enter the **OAuth Client ID** and **OAuth Client Secret** printed by `haspra setup`.
- Approve the 120-second OAuth consent prompt inside `http://127.0.0.1:5101` to issue short-lived `haspra_at_*` tokens.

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

## Rotating Static PAT Safely {#rotate-pat}

```bash
haspra token rotate --mode grace_10m
haspra token rotate --mode revoke_now
```
