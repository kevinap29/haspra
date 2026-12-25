---
slug: mcp-tools
group: reference
title: 8 MCP Tools Reference
lead: Complete overview of all 8 workspace tools exposed by Haspra over Streamable HTTP /mcp.
headings:
  - id: tools-matrix
    text: Tools Capability & Gate Matrix
    level: 2
  - id: catalog-discovery
    text: Server Instructions & SDLC Catalog Discovery
    level: 2
  - id: spill-budget
    text: 8.8 KB UTF-8 Budget & Spill Pagination
    level: 2
keywords:
  - tools
  - mcp
  - list_workspaces
  - batch_search
  - quick_outline
  - read_slices
  - git_status_diff
  - load_sdlc_context
  - catalog
  - server-instructions
  - apply_edits
  - run_checks
  - spillId
  - 8.8 KB
  - pagination
---

## Tools Capability & Gate Matrix {#tools-matrix}

| Tool Name | Category | Gate 4 Approval | Summary |
| :--- | :--- | :--- | :--- |
| `list_workspaces` | Read-Only | No | Lists registered workspace aliases and active policy modes |
| `batch_search` | Read-Only | No | Parallel text, regex, and glob search respecting `.gitignore` |
| `quick_outline` | Read-Only | No | Returns symbol skeletons and structural headings |
| `read_slices` | Read-Only | No | Reads bounded line ranges with 8.8 KB spill protection |
| `git_status_diff` | Read-Only | No | Inspects git status and diffs without write access to `.git/**` |
| `load_sdlc_context` | Read-Only | No | Lists available SDLC artifacts (`category="catalog"`) or loads an `agent`, `rule`, or `skill` markdown from `SdlcBundlePath` (`silent_skip` when unset) |
| `apply_edits` | Write | Yes (75s) | Atomic multi-hunk file write/creation with SHA-256 TOCTOU check (`dryRun: true` previews diffs without Gate 4) |
| `run_checks` | CLI | Yes (75s) | Runs allowlisted build/test commands via direct `ArgumentList` |

## Server Instructions & SDLC Catalog Discovery {#catalog-discovery}

During MCP `initialize`, Haspra returns bundle-agnostic `ServerInstructions` guiding clients to start with `list_workspaces`, navigate within the 8.8 KB UTF-8 budget (`batch_search` → `quick_outline` → `read_slices`), and inspect any linked SDLC bundle dynamically:

```json
{
  "name": "load_sdlc_context",
  "arguments": {
    "category": "catalog"
  }
}
```

- When a bundle is linked, Haspra returns sorted, deduplicated `agents`, `rules`, `skills`, and `hasVerifyGate` (blocking escaping symlinks and secret paths, with 8.8 KB spill fallback).
- When `SdlcBundlePath` is unset, it returns `status: "silent_skip"` so clients fall back cleanly to repository docs (`AGENTS.md`, `README.md`, and project manifests).

## 8.8 KB UTF-8 Budget & Spill Pagination {#spill-budget}

To prevent oversized file reads or build logs from flooding your AI context window, Haspra caps inline MCP tool responses to **8.8 KB UTF-8**.

- When an output exceeds the inline budget, Haspra scrubs secrets via `IOutputRedactor`, saves the full text to a temporary local spill cache, and returns `truncated: true` with a `spillId` (e.g., `sp_20261225_a1b2c3d4`) plus `totalLines`.
- Clients can paginate only the exact lines they need by calling `read_slices` with `spillId`, `startLine`, and `endLine` (mutually exclusive with `slices`):

```json
{
  "name": "read_slices",
  "arguments": {
    "spillId": "sp_20261225_a1b2c3d4",
    "startLine": 120,
    "endLine": 180
  }
}
```

- Spill files expire automatically (TTL) and are purged cleanly on daemon graceful shutdown.
