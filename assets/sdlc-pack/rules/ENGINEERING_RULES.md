# SDLC Engineering Rules

- **DB-First Mandatory:** No Migration-First/Code-First (`dotnet ef migrations`, `dotnet ef database update`), no direct DB CLI execution (`sqlcmd`, `Invoke-Sqlcmd`, `sqlite3`, `psql`, `mysql`, `sqlpackage`), and use LINQ/EF when already present (no raw SQL template strings). *(Third-party repo opt-out via `.antigravity-sdlc.json` `"preset": "db-first-strict" | "code-first" | "third-party-relaxed"` or explicit keys `allowEfMigrations`, `allowDirectDbCli`, or `<!-- antigravity-sdlc: ... -->` in `AGENTS.md`; strict defaults when absent.)*
- **Git Branching & Safety (Non-Overridable):** Never push directly to `main`, `master`, `production`, or `develop`, and never run `git commit`, `git push --force`, `git reset --hard`, or `git clean -fd` autonomously; always work on feature branches and open a PR.
- **Token Efficiency:** Read only task-relevant files; avoid full-repo scans unless necessary.
- **DRY & Reuse:** Check existing helpers, validators, or queries before adding new ones.
- **Zero Regression:** Preserve existing contracts and run relevant test suites before finishing.
- **Testing & Safety:** Write targeted unit tests for every behavioral change; never weaken assertions to pass tests. Prefer explicit typing, structured logging, parameterized queries, and zero hardcoded secrets.
- **KISS & Atomic:** Write the simplest valid solution; ensure atomic DB mutations (transactions / affected-row checks) and proper `IDisposable` cleanup.
- **Doc Sync & Pruning:** Update or remove stale docs/comments when adding, changing, or deleting features.
- **PowerShell & RTK:** In Windows PowerShell, use `;` (not `&&`) to chain commands. If `curl` payloads or compile errors are condensed by RTK, use `rtk recall <hash>`, `rtk bypass <cmd>`, or `Invoke-RestMethod`. When optional `agy-fast` MCP is active, use its local batching (`<= 8.8 KB` inline cap) alongside `rtk` for built-in `run_command`, while strictly observing DB-first, Git safety, and destructive-wipe guardrails.
