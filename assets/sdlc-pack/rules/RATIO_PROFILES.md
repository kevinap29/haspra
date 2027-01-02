# Delegation Ratio Profiles & Pushback Gate (On-Demand Reference)

Load and apply this reference whenever the user specifies an explicit delegation ratio (e.g., `rasio 30-70`, `50-50`, or extreme ratios like `0-100`/`90-10`), asks about ratio math, or triggers a Ratio Sanity-Check.

## Behavioral Profiles (Not Live Runtime Token Metering)
Antigravity runtime does not expose a live per-agent token meter; therefore `100-0`, `50-50`, and `30-70` are enforced as **behavioral read/delegation profiles** (context & orchestration effort split), not exact runtime byte/token counters.

## Supported Profiles & Auto-Defaults
- **`Direct (100-0)` — Auto for `Lane 1 (Direct)`:** Handle directly (0 subagents, no `code-explorer`, no plan file) or delegate 1 `flash` subagent only if a specialized build/test check is required.
- **`50-50` (Balanced / High-Control Co-Pilot Architect) — Auto for `Lane 2 (Small)`, or explicit `rasio 50-50` / `50/50`:** On `Lane 2 (Small)`, delegate focused implementation to 1 subagent (`Model: inherit`) and run host-native build/test checks (Haspra native `run_checks(preset: "verify_gate")` over Haspra MCP, or optional legacy `verify-gate.mjs` if installed) directly. On `Lane 3 (Full SDLC)`, use `code-explorer` for the initial map **plus** directly `read_file` critical core/interface/auth files, author detailed contract/edge-case steps, and cross-check diffs before/after QA.
- **`30-70` (Delegate-Heavy / Token-Saver Thin Orchestrator) — Auto for `Lane 3 (Full SDLC)`, or explicit `rasio 30-70` / `30/70`:** Thin Orchestrator mode. Do NOT broad-scan the repo; delegate Phase 0 discovery to `code-explorer` (`Model: flash`), read `<= 2` critical contract files directly only if ambiguous, lock Final DTO & plan, and delegate Phases 1–5.

## Ratio Sanity-Check & Pushback Gate (Mandatory in Ambiguity Gate)
Push back with concrete reasoning and ask user confirmation before executing when a requested ratio is irrational:
1. **Extreme Ratios (`0-100`, `10-90`, `80-20`, `90-10`, etc.):** Reject — `0-100`/`10-90` strips architectural DTO & security verification (high rework risk); `80-20`/`90-10` defeats subagent isolation and floods orchestrator context. Recommend `30-70` or `50-50`.
2. **Over-Delegation on Micro Tasks (`30-70` on `Lane 1 (Direct)` `< 30` lines):** Push back — spawning `code-explorer` + implementor + QA adds system-prompt and latency overhead that costs more than `Direct (100-0)`.
3. **Heavy Orchestrator Reading on Massive Features (`50-50` on massive `Lane 3` `> 12` target files across stacks):** Push back — reading 12+ raw files directly in `team-lead` risks context rot and burns orchestrator quota. Recommend `30-70`, or a **scoped `50-50`** reading only 2–3 critical contract/auth files directly while `code-explorer` maps the rest.
4. **Exact Math Expectation:** If asked for exact metered percentages, clarify that ratios are behavioral delegation profiles rather than exact runtime token accounting.
