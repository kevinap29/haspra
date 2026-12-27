---
slug: mcp-tools
group: reference
title: 8 MCP Tools Reference
lead: Complete overview of all 8 workspace tools exposed by Haspra over Streamable HTTP /mcp and local --stdio with JSON Schema 2020-12 constraints and typed outputSchema.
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
| `load_sdlc_context` | Read-Only | No | Lists available SDLC artifacts (`category="catalog"`) or loads an `agent`, `rule`, or `skill` markdown from custom `SdlcBundlePath` or the Built-In Embedded SDLC Pack (`silent_skip` when neither is active) |
| `apply_edits` | Write | Yes (75s) | Atomic multi-hunk file write/creation with SHA-256 TOCTOU check (`dryRun: true` previews diffs without Gate 4) |
| `run_checks` | CLI | Yes (75s) | Runs allowlisted build/test commands via direct `ArgumentList` or `preset: "verify_gate"` (native C# or custom bundle) |

> **JSON Schema 2020-12 & Typed `outputSchema` (`v1.1.3`+):** Across both Streamable HTTP `/mcp` and `--stdio`, all 8 tools advertise MCP behavioral annotations (`ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld=false`), formal **JSON Schema 2020-12** input constraints (`enum`, `minimum`/`maximum`, `minLength`/`maxLength`, `minItems`/`maxItems`) via `HaspraMcpSchemaOptions`, and strongly typed **`outputSchema`**. Successful responses return **both** `content[0]` (`TextContentBlock` JSON for backward compatibility) and **`structuredContent`** (MCP `2025-06-18`+).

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

- When Built-In Pack or a custom bundle is active, Haspra returns `source` (`"builtin"` or `"custom"`), sorted/deduplicated `agents`, `rules`, `skills`, `hasVerifyGate`, and whole-word `skillTriggers` (blocking escaping symlinks and secret paths, with 8.8 KB spill fallback).
- When neither is enabled, it returns `status: "silent_skip"` so clients fall back cleanly to repository docs (`AGENTS.md`, `README.md`, and project manifests).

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
