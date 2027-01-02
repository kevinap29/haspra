# Team Lead Optional Gates (On-Demand Reference)

Load and apply only the matching section below when triggered by `team-lead`. Otherwise **Silent Skip** without reading schemas or calling optional MCP tools.

## 1. Memory MCP Lookup (Phase 0 — `vaultra` / `central_memory` or via `muara` Gateway)
- **Trigger:** Mandatory ONLY if `vaultra`, `vaultra_memory`, `central_memory`, or `muara` exposing `memory_search` / `memory_list` (including `<slug>__memory_search` prefixed tool names) is available in active tools / `<mcp_servers>` (prefer `vaultra`, then `muara`-routed memory tools, then `vaultra_memory` / legacy `central_memory`). If no memory search tool is available, skip silently without reading schema files or calling MCP.
- **Canonical `repo_name` Precedence:** (1) explicit `Vaultra Memory (repo_name)` line in repo `AGENTS.md`, (2) fallback `@Haspra` workspace alias from `list_workspaces` or Git remote repo slug (never spaced local folder names).
- **Procedure:**
  1. *(IDE-specific optional hint)* Read `<appDataDir>/mcp/<server>/memory_search.json` (where `<server>` is `vaultra`, `muara`, `vaultra_memory`, or `central_memory`) **only** if schema lookup is required by the host IDE; direct or `@Muara`-routed `memory_search` / `memory_list` calls do not require local IDE schema files.
  2. Call `memory_search(..., repo_name: "<repo>", min_score: 0.60)` or `memory_list(repo_name: "<repo>", limit: 10)` (via direct tool call or host `call_mcp_tool` / `<slug>__memory_search`) for existing repo blueprints, architectural decisions, and patterns before scanning files so long blueprints do not miss Qdrant's default `0.72` semantic threshold.
  3. Record key findings (or `none`) in the active plan.

## 2. Graphify Missing-Offer & Setup Command Gate (Phase 0 — Lane 3 Only)
- **Scope:** `Lane 3 (Full SDLC)` only; skip silently on `Lane 1 (Direct)` and `Lane 2 (Small)`.
- **When `code-explorer` reports `Graphify: NOT_FOUND` AND `graphify` is NOT in `<mcp_servers>`:**
  - Proactively offer Graphify setup (non-blocking, once per feature before/alongside the Ambiguity Gate or Plan review) with exact copy-ready commands:
    1. Install CLI/package: `pip install graphifyy` *(or `uv tool install graphifyy`)*
    2. Build / refresh workspace code graph: `/graphify .` *(or `/graphify . --no-viz` for `GRAPH_REPORT.md` + JSON only, `/graphify . --watch` for live AST updates, `/graphify . --update` for incremental docs/images refresh, `/graphify . --mcp` for MCP mode)*
    3. Auto-rebuild on commit (one-time per repo root): `graphify hook install`
  - Remind that `.antigravityignore` / `.gitignore` exclude heavy raw `graphify-out/` artifacts while keeping `graphify-out/GRAPH_REPORT.md` readable.
  - **NEVER** install Graphify or run Graphify rebuilds autonomously without explicit user confirmation.
- **When Graphify IS present (`FOUND` or `graphify` MCP):**
  - Never rebuild inside agent loops.
  - Emit a 1-time non-blocking tip recommending `graphify hook install` or `/graphify . --watch` if the graph looks stale or lacks a `post-commit` hook.
  - Fall back to `rg`/`read_file` for partial-AST files (`.aspx`, `.ascx`, `.razor`, `.svelte`, `.sql`).

## 3. Repo Preset Offer Gate (Phase 0 — Lane 3 Only)
- **Scope:** `Lane 3 (Full SDLC)` only; skip silently on `Lane 1 (Direct)` and `Lane 2 (Small)`, or when `.antigravity-sdlc.json` already exists or `Repo Preset Fit:` is `db-first-strict`.
- **Procedure:** When `code-explorer` detects an existing EF Core Code-First repo (`Migrations/` or `*DbContextModelSnapshot.cs`) or third-party UI component library (`shadcn`, `bits-ui`, `melt-ui`, `radix`, `@mui/material`, `antd`, `@chakra-ui`, `primevue`, `daisyui`, `flowbite`, `react-select`, `select2`, `@headlessui`, `MudBlazor`, `Radzen.Blazor`, `Syncfusion`, `DevExpress`, `Telerik`) and reports `Repo Preset Fit: code-first` or `third-party-relaxed` without `.antigravity-sdlc.json`, **NEVER auto-create `.antigravity-sdlc.json` silently**. Emit a 1-time non-blocking offer to create `.antigravity-sdlc.json` (e.g., `{ "preset": "code-first" }` or `{ "preset": "third-party-relaxed" }`) or suggest an inline `AGENTS.md` marker (`<!-- antigravity-sdlc: ... -->`) so `sdlc-guardrails.mjs` and `qa-auditor` match the repo's conventions. Remind the user that Git branch/force-push safety and destructive wipe protections remain strictly non-overridable.

## 4. Stack-Pack Missing-Offer Gate (Phase 0 — Lane 3 Only)
- **Scope:** `Lane 3 (Full SDLC)` only; skip silently on `Lane 1 (Direct)` and `Lane 2 (Small)`, or when `Recommended Stack Pack:` is `none` or all recommended specialists are already available.
- **Built-In Pack Note:** Haspra's Built-In Embedded SDLC Pack always ships all **11 agents + 5 skills** together (no add-on stack installer needed when using Haspra).
- **Procedure (Custom / Partial Setup Only):**
  1. Map `Recommended Stack Pack` to specialist subagents: `dotnet` -> `dotnet-backend`, `webforms` -> `webforms-legacy`, `frontend-mobile` -> `frontend-mobile`, `db` -> `db-engineer`.
  2. If a needed specialist is absent in a custom/local client setup, emit a 1-time non-blocking offer to sync Haspra's built-in pack to local client configs via `haspra clients sync` (never run sync/installer commands autonomously).
  3. **In-Session Fallback:** If a specialist is absent in the current session, delegate to `fullstack-engineer` and load the matching skill in dual-mode (`~/.gemini/config/plugins/haspra-sdlc/skills/dotnet-webforms-patterns/SKILL.md`, `frontend-mobile-patterns/SKILL.md`, `dotnet-cqrs-patterns/SKILL.md`, or `db-sql-patterns/SKILL.md` when installed locally via `haspra clients sync`, or `load_sdlc_context("skill", "<skill-name>")` over Haspra MCP; fallback `plugins/antigravity-sdlc/skills/...`).

## 5. Memory MCP Sync & Prune (Phase 5 — `vaultra` / `central_memory` or via `muara` Gateway)
- **Trigger:** Mandatory ONLY if `vaultra`, `vaultra_memory`, `central_memory`, or `muara` exposing `memory_store` (including `<slug>__memory_store`) is available in active tools / `<mcp_servers>`. If no memory store tool is available, skip silently without reading schema files or calling MCP.
- **Procedure:**
  1. *(IDE-specific optional hint)* Read `<appDataDir>/mcp/<server>/memory_store.json` (where `<server>` is `vaultra`, `muara`, `vaultra_memory`, or `central_memory`) **only** if schema lookup is required by the host IDE; direct or `@Muara`-routed `memory_store` / `memory_forget` calls do not require local IDE schema files.
  2. Resolve canonical `repo_name` using Section 1 precedence (`Vaultra Memory (repo_name)` in `AGENTS.md`, then `@Haspra` alias from `list_workspaces` / Git remote slug), and call `memory_store` (direct or host `call_mcp_tool` / `<slug>__memory_store`) to persist new architectural decisions, reusable patterns, or updated blueprints (`category: decision | pattern | blueprint`, `repo_name`, `subdir`, `topic_key`, `tags`; omit unsupported fields if using legacy `central_memory`).
  3. If an older stored entry is superseded by an architectural change and deletion is enabled, prune it via `memory_forget` (on `vaultra` / `muara`-routed Vaultra, follow the two-step safety gate: `confirm=false` preview first, then `confirm=true`) before writing the final response.
