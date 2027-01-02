# Changelog

All notable changes to **Haspra** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.1.6] - 2027-01-02

### Added
- **Memory MCP Lookup & Phase 5 Release/Changelog Gates (`assets/sdlc-pack/`, `docs/skills/haspra-workspace-lead.md`, `AGENTS.md`):**
  - Added canonical `repo_name` resolution precedence (`Vaultra Memory (repo_name)` in `AGENTS.md` -> `@Haspra` workspace alias / Git remote slug; dogfooded in Haspra's own `AGENTS.md`).
  - Added semantic-only Qdrant anti-miss query guidance (`min_score: 0.60` / `memory_list(repo_name, limit: 10)`) in Phase 0 and proactive Phase 5 `CHANGELOG.md` + version-manifest parity checking (including `pack.manifest.json` `packVersion`).
- **v1.1.6 SDLC Pack Dual-Mode & Parity Regression Test (`EmbeddedSdlcPackAndGuardrailTests.cs`):** Added automated assertions verifying P1–P7 fixes and dual-mode `haspra-sdlc` + `load_sdlc_context` references (**706/706** Release tests passing).

### Changed
- **Dual-Mode Built-In SDLC Pack & Contradiction Cleanup (`assets/sdlc-pack/`):**
  - Reconciled `qa-auditor.md` so `agy-fast` mutations/`run_checks` remain forbidden while Haspra MCP `run_checks(preset: "verify_gate")` is explicitly permitted when running via Haspra MCP.
  - Aligned all 9 plugin-path SDLC files to **dual-mode** (`~/.gemini/config/plugins/haspra-sdlc/...` locally via `haspra clients sync` or `load_sdlc_context(category, name)` over Haspra MCP, keeping `agy-fast`/`rtk` optional/Silent Skip and legacy `antigravity-sdlc` fallback).
  - Updated `ui-prototyper.md` (removed unallowlisted `npx -y modern-web-guidance@latest` from Gate 2 MCP flow), `team-lead.md` (`### Memory MCP Sync`), `TEAM_LEAD_OPTIONAL_GATES.md` (Built-In Pack 11 agents/5 skills wording, IDE-optional `call_mcp_tool`/schema-file hints), `ENGINEERING_RULES.md` (added `production` protected branch), and `frontend-mobile-patterns/SKILL.md` (Microsoft Learn Docs MCP parity for MAUI/Blazor).
- **Admin UI (`:5101`), Bilingual Website, README & Internal Docs Sync:**
  - Updated `ApprovalQueue.svelte` (conditional `Guardrail (Native C#):` vs `sdlc-guardrails.mjs:` label using `host.sdlcGuardrailStatus` with zero backend DTO change), `App.svelte` (explicit `SilentSkip` status bar branch), and `SdlcBundleModal.svelte` (generalized custom local bundle copy/placeholder).
  - Updated `website/` Gate 2 EN/ID cards, `cli-troubleshooting.md` example `config.json` (`useBuiltInSdlcPack`, `sessionRuleTtlMinutes`, `autoApproveFullTtlMinutes`), `admin-dashboard.md` keywords (removed stale `antigravity-custom-agents`), removed unused `EXTERNAL_LINKS.companionAgents`, synced `demo.html` mock state to `BuiltIn` / `v1.1.6`, added archival banner to `docs/Haspra Prototype Documentation.md`, and synced `README*.md`, `docs/Haspra Specification.md`, and `docs/{en,id}/installation-and-usage.md` with Built-In Pack defaults and `v1.1.6` Docker tags.

## [1.1.5] - 2027-01-01

### Added
- **Clean-Room Anti-Slop Hardening & Pre-Disk Gate 4 Downgrade (`DiffAntiSlopScanner`, `AtomicEditEngine`, `ApplyEditsSlice`, `Gate3PolicyEvaluator`, `ApprovalQueue.svelte`):**
  - Expanded `DiffAntiSlopScanner` with strict **Objective Defect (`ERROR`)** rules (`chat-leftover`, `truncation-placeholder` evaluated before comment early-return, `broken-empty-link` for empty Markdown links/`href="#"`/`javascript:void(0)`) and **Advisory (`WARNING`)** `unsafe-ts-cast` (`as unknown as`/`as any as`), hardened with `RegexOptions.CultureInvariant`, `4096`-char line caps, and `RegexMatchTimeoutException` fail-safe handling.
  - Added in-memory write-time Anti-Slop scanning inside `AtomicEditEngine.PrepareAsync` (redacted via `IOutputRedactor`); objective `ERROR` defects automatically downgrade `Auto-Approve (Safe)` and bypass `SessionRule` matching to require manual Gate 4 approval, rendered safely via plain Svelte text interpolation in `:5101` `ApprovalQueue.svelte` (zero `{@html}`).
  - Added **Visual Anti-Slop Rules** to `assets/sdlc-pack/rules/UI_STANDARDS.md` and `agents/qa-auditor.md`.
- **Single-Source-of-Truth Version Manifest Parity Guard (`TelemetryAndSchemaV2Tests.cs`):** Added an xUnit guard verifying version parity across `Directory.Build.props`, `HaspraVersion.FallbackVersion`, `server.json`, `admin-ui/package.json`, `website/package.json`, and `assets/sdlc-pack/pack.manifest.json` (**705/705** tests passing).

### Security
- **Muara Gateway Token (`mur_*`) Redaction Parity (`OutputRedactor.cs`, `PathAndSecretGuardTests.cs`):** Added `MuaraTokenRegex()` scrubbing all 7 Muara token prefixes (`mur_{live,at,rt,sec,code,sess,poll}_*`) alongside `haspra_*` and `vlt_*`.

### Changed
- **Muara Gateway & 6-Upstream MCP Ecosystem Sync (`assets/sdlc-pack/`, `docs/skills/haspra-workspace-lead.md`, `website/src/content/docs/{en,id}/mcp-clients.md`):** Updated SDLC pack agents, rules, and skills to use capability/gateway-aware MCP detection (preventing false Silent Skip behind `@Muara`), added **Microsoft Learn Docs MCP**, **GitHub Read-Only MCP**, and **Svelte MCP** guidance, fixed legacy plugin path in `webforms-legacy.md`, and documented Muara pairing (`CallTimeoutSec >= 180s` above Gate 4's `75s` timeout + `host.docker.internal` in `AllowedHosts`).
- **Glama TDQS Tool Description Polish & Windows CI Anti-Flake (`HaspraMcpTools.cs`, `CliDxAndUpdateTests.cs`):** Added explicit sibling-tool routing guidance across all 8 MCP tools, fixed the stale `run_checks` return-field description to match `RunChecksOutput`, and increased the Windows PowerShell syntax/parity test timeout from `20s` to `60s` with `Kill(entireProcessTree: true)`.

## [1.1.4] - 2026-12-28

### Added
- **Head+Tail Inline Truncation for `run_checks` (`SpillCacheStore`, `ControlledProcessRunner`, `NativeVerifyGateRunner`):** Added UTF-8 & `Rune`-boundary-safe, newline-aligned `TruncateHeadTailUtf8Safe(text, maxBytes, tailRatio = 0.65)` and wired it into `stdout` inline budgeting across `ControlledProcessRunner` and `NativeVerifyGateRunner` so final test summaries (`Passed/Failed/Total`) stay visible inline while preserving `stderr` reservation and full `spillId` pagination.
- **Automated Docker OCI Smoke CI (`scripts/docker-smoke.sh`, `.github/workflows/docker-smoke.yml`, `release.yml`):** Added a native Docker Engine smoke test verifying pinned non-root UID/GID `10001:10001`, minimal `git` availability, named-volume persistence across ephemeral container recreation (`config.json`, `haspra.db` `0600`), and live `--stdio` MCP `list_workspaces` (`isOnProtectedBranch: true`) + `git_status_diff` against a mounted Git repo; gated `publish-docker` in `release.yml` with the same single-build smoke check before pushing to GHCR.

### Fixed
- **Accurate Net Token-Savings Telemetry & Anti-Double-Counting (`ReadSlicesSlice`, `AuditBehavior`, `AuditSlices`, Admin UI `:5101`):** Tagged `read_slices(spillId)` pagination audits with `isSpillRead: true` (`rawBytes: 0`, `spillId: null`) without SQLite schema changes; updated `TokenSavingsAggregator.ComputeAsync` and live SSE updates in `admin-ui` (`console.svelte.ts`, `TokenSavingsCard.svelte`) to deduct spill read-back bytes from gross withheld savings (`NetSavedBytes = Max(0, GrossSavedBytes - SpillReadBytes)`) and prevent `SpillCount` / `TotalRawBytes` inflation, exposing optional `grossSavedBytes`, `spillReadBytes`, and `spillReadCalls` fields.
- **SHA-256 GitHub Actions Exact-SHA Checkout (`ci.yml`, `codeql.yml`, `pages.yml`, `release.yml`, `docker-smoke.yml`):** Standardized all workflows to fetch exact `$EXPECTED_SHA` first (with `$TARGET_REF` fallback), eliminating false SHA-mismatch failures during rapid consecutive merges to `main`.
- **Docker Container Git & `GitContextService` Resilience (`deploy/glama.Dockerfile`, `GitContextService.cs`):** Installed minimal `git` (`--no-install-recommends`), configured container-scoped `safe.directory '*'`, pinned non-root `haspra` to `10001:10001`, and caught `Win32Exception` when `git` is absent from host `PATH`.

### Changed
- **SvelteKit 3 & Anti-Speculative Navigation Guard (`docs/skills/haspra-workspace-lead.md`, `assets/sdlc-pack/`):** Added explicit rules to verify config filenames via `batch_search` glob before calling `quick_outline`/`read_slices` and updated embedded SDLC agents/skills to recognize SvelteKit 3 `vite.config.*` alongside optional legacy `svelte.config.*`.
- **Docker Docs Parity & Bundled Dependency Updates:** Synced persistent named-volume (`-v haspra-data:/home/haspra/.config/haspra`) examples and Linux `chown 10001:10001` bind-mount notes across landing page, `README*.md`, and bilingual docs; includes `FluentValidation` `11.12.0`, `Microsoft.NET.Test.Sdk` `17.14.2` (CVE-2026-105544), `xunit.runner.visualstudio` `3.1.5`, `server.json` `<= 100` char schema guard test, and GitHub Actions updates (**700/700** automated tests passing).

## [1.1.3] - 2026-12-27

### Added
- **TDQS JSON Schema 2020-12 & Typed `outputSchema` (`HaspraMcpSchemaOptions`, `HaspraMcpTools`):** Ported `HaspraMcpSchemaOptions` and shared `AddHaspraMcpTools()` registration across both HTTP `/mcp` and `--stdio` transports, translating `.NET DataAnnotations` (`[Range]`, `[MinLength]`, `[MaxLength]`, `[AllowedValues]`) into JSON Schema 2020-12 keywords and advertising typed `outputSchema` + dual `TextContentBlock` & `StructuredContent` across all 8 MCP tools with zero breaking changes.
- **Official MCP Registry (`server.json`) & GHCR OCI Publish (`release.yml`, `deploy/glama.Dockerfile`):** Added root `server.json` (`2025-12-11/server.schema.json`, `io.github.kevinap29/haspra`, `ghcr.io/kevinap29/haspra:1.1.3`), added `io.modelcontextprotocol.server.name="io.github.kevinap29/haspra"` OCI label + `/p:EnableSourceControlManagerQueries=false` in `deploy/glama.Dockerfile`, and added a SHA-256-compatible `publish-docker` job in `.github/workflows/release.yml`.

### Security
- **Vaultra Companion Token Redaction (`OutputRedactor.cs`):** Extended `OutputRedactor` to redact all 7 Vaultra MCP token prefixes (`vlt_live_*`, `vlt_at_*`, `vlt_rt_*`, `vlt_sec_*`, `vlt_code_*`, `vlt_sess_*`, `vlt_poll_*`) alongside `haspra_*` tokens.
- **Tightened OAuth Consent CSP (`OAuthEndpoints.cs`):** Added `base-uri 'self'; form-action 'self'` to `GET /oauth/authorize` Content-Security-Policy header.

### Changed
- **Two-Way Vaultra MCP Ecosystem Sync & Full Docs/Landing Website Alignment:** Accepted `vaultra` and `vaultra_memory` aliases in embedded SDLC pack (`team-lead.md`, `TEAM_LEAD_OPTIONAL_GATES.md`), added bundle-agnostic optional Memory MCP (Silent Skip) guidance to `docs/skills/haspra-workspace-lead.md`, upgraded the landing page Hero & QuickStart (`HeroSection.svelte`, `constants.ts`, `i18n.ts`) with 4 install/run tabs (`Windows`, `Linux / macOS`, `Docker GHCR`, `Local --stdio`), synchronized all EN/ID docs (`quick-start.md`, `installation-update.md`, `mcp-tools.md`, `architecture-security.md`, `admin-dashboard.md`, `mcp-clients.md`), `README*.md`, and `AGENTS.md` with v1.1.3 runtime capabilities (Docker/OCI, Built-In SDLC Pack, `doctor`/`clients sync`, Token-Savings telemetry, JSON Schema 2020-12/`outputSchema`, and Vaultra pairing), and cross-linked Vaultra MCP in the docs website footer (**697/697** automated tests passing).

## [1.1.2] - 2026-12-27

### Fixed
- **Pure `haspra doctor --json` Stdout & EF Core Log Filtering (`HaspraHostEntryPoint.cs`):** Cleared default console logging providers for CLI invocations (`doctor`, `setup`, `init`, `check-config`, `token`), raised `DbLoggerCategory.Database.Command` to `LogLevel.Warning` in daemon mode, switched host lifetime to `await using var app`, and added an end-to-end `HaspraHostEntryPoint.RunAsync(["doctor", "--json"])` regression test so `ConvertFrom-Json` / `jq` receive 100% clean JSON on stdout.
- **Canonical `Apache-2.0` License Detection (`LICENSE`, `NOTICE`):** Replaced `LICENSE` with verbatim canonical Apache License 2.0 text and moved attribution into `NOTICE` so GitHub and directory scanners detect `Apache-2.0` instead of `NOASSERTION`.
- **Svelte 5 Dialog Unmount Cleanup (`website/`):** Migrated `SupportModal.svelte` and `SearchModal.svelte` from `bind:this` + `$effect` to Svelte 5 `{@attach}` attachments with deterministic unmount cleanup.

### Changed
- **Built-In SDLC Pack Ready for Full `vaultra` + `haspra-sdlc` Migration (`assets/sdlc-pack/`):** Updated `team-lead.md`, `TEAM_LEAD_OPTIONAL_GATES.md`, `qa-auditor.md`, `frontend-mobile.md`, `devops-release.md`, `fullstack-engineer.md`, `RATIO_PROFILES.md`, and `frontend-mobile-patterns/SKILL.md` to auto-detect `vaultra` or `central_memory` MCP (preferring `vaultra` with two-step `memory_forget`), point plugin paths to `~/.gemini/config/plugins/haspra-sdlc/` (with `antigravity-sdlc` fallback), and support native stack build/test verification without requiring external `verify-gate.mjs`.
- **OSS Community Health 100%, Glama.ai Parity & GitHub Sponsors:** Added `.dockerignore`, `CODE_OF_CONDUCT.md`, `CONTRIBUTING.md`, `SECURITY.md`, `.github/ISSUE_TEMPLATE/*`, `.github/PULL_REQUEST_TEMPLATE.md`, `.github/dependabot.yml`, static `website/static/{favicon.svg,logo-400.png}`, Glama.ai score badge & backlink in `README.md` / `README.id.md`, and GitHub Sponsors across `.github/FUNDING.yml`, READMEs, and the docs website (**696/696** automated tests passing).

## [1.1.1] - 2026-12-27

### Security
- **Gate 3 Human-in-the-Loop Supervision Hardening (`AlwaysAsk` Lock, SessionRule Parity/TTL & Auto-Approve Full TTL):**
  - Enforced **`AlwaysAsk` absolute precedence** over in-memory `SessionRules` across `apply_edits` and `run_checks` (`SessionScopeOptions = []` on Gate 4 cards) and immediately purges existing workspace rules when switching a workspace to `AlwaysAsk` or `ReadOnly`.
  - Closed the `run_checks` `SessionRuleStore.TryMatchRunChecks` parity gap by re-verifying `Gate3PolicyEvaluator.IsSafeRunChecksCommand(...)` on every match and restricting *Approve for Session* options strictly to Safe-allowlisted commands (blocking `dotnet format` without `--verify-no-changes`, `npm -w/--workspace`, MSBuild `-p:`/`--` overrides, and freeform `node`/`python`/`dotnet publish` session rules).
  - Added configurable `SessionRuleTtlMinutes` (default `60`, range `5..1440`) with lazy expiry pruning + `session_rules_updated` SSE sync, auto-cleared all active Session Rules whenever `LoopBreaker` trips (preventing stale rule reactivation on Dismiss), and added `AutoApproveFullTtlMinutes` (default `30`, `0` or `5..240`) so Global `Full` mode automatically downgrades to `OFF` with SSE broadcast and SQLite audit logging.

### Fixed
- **Linux/macOS Single-File `haspra update --restart` Assembly Preload (`SelfUpdateCommand`):** Eagerly preloads post-swap dependencies (`System.Diagnostics.Process`, `ProcessStartInfo`, `HttpClient`, `ServiceManagerCommand`, `ClientsSyncCommand`) before `AtomicSwapBinaryAsync` on non-Windows single-file builds and delegates Unix service restarts to the freshly swapped binary (`targetExePath service restart`) with safe in-process fallback, preventing `Could not load file or assembly 'System.Diagnostics.Process'` after replacing the running single-file executable.

### Changed
- **Admin UI (`:5101`) & Bilingual Supervision Docs:** Added live remaining TTL badges in `SessionRulesDrawer.svelte` and `Auto-OFF` countdown in `StatusBanners.svelte` for Global `Full` mode, documented **Google Gemini Web MCP Supervision & Responsible Use** in EN/ID docs and READMEs, and synced all 11 version/changelog manifests (including `website/src/lib/i18n.ts` `694/694` test count parity).

## [1.1.0] - 2026-12-26

### Added
- **Built-In Embedded SDLC Pack & Native C# Guardrails (Zero Node.js):** Bundled 11 SDLC agents, 4 engineering/UI rules, 5 domain skills, and `pack.manifest.json` (with whole-word `skillTriggers`) directly inside the `.NET 10` binary via `<EmbeddedResource>` (`HASPRA002` fail-fast guard). Ported deterministic SDLC command guardrails (`DB-First`, Git safety, wipe protection, shell/substitution recursion, PowerShell `-EncodedCommand`, opt-out detection) to native C# (`BuiltInSdlcGuardrailEvaluator`) and exposed standalone `haspra guardrail-check` for zero-Node IDE hooks.
- **Option 1A Strict Non-Breaking Upgrade (`UseBuiltInSdlcPack`):** Enforces priority `custom SdlcBundlePath > BuiltIn > SilentSkip`. Existing v1.0.x configs omitting `useBuiltInSdlcPack` keep `SilentSkip` with a 1-click migration banner in the Admin Console (`:5101`), while fresh installs (`haspra init` / `haspra setup`) enable `useBuiltInSdlcPack: true` by default (`--sdlc-bundle builtin|none|<path>`).
- **Native Multi-Stack `verify_gate` & Zero-Dep Diff Anti-Slop Scanner (`Haspra.Execution`):** Added `NativeVerifyGateRunner` (auto-detecting `.NET` `.slnx`/`.sln`/`.csproj`, monorepo `Node/npm` + Vitest `-- --run`, and `Python` `pytest`, respecting `.gitignore` and always enforcing `--no-custom-commands`) and `DiffAntiSlopScanner` (scanning strictly added `+` lines for `file:///`, stray debug statements, empty `catch`, and hardcoded home paths).
- **Cross-OS Diagnostics (`haspra doctor [--json]`):** Non-destructive checks across `config.json`, `secrets.dat` (Unix `0600` / Windows DPAPI), SQLite WAL & `user_version`, loopback `:5100`/`:5101` probes, `rg`, SDLC pack status, workspaces/protected branches, and detected local IDE clients (exit `0` OK, `1` ERROR, `2` WARN).
- **Opt-In 7-Target Client Sync (`haspra clients detect|sync|unsync`):** Syncs built-in SDLC packs across `antigravity` (`~/.gemini` + zero-Node `hooks.json` + optional safe `mcp_config.json` merge), `claude`, `codex`, `cursor`, `opencode`, `copilot`, and `standard` (`.agents/` `agentskills.io`) with `.haspra-managed.json` SHA-256 ownership tracking (`--dry-run`, `--force`, `--with-mcp-config`, `--no-hooks`) and a strict `director-agent` non-collision guard.
- **Local `--stdio` MCP Transport & Glama.ai Packaging:** Added `haspra --stdio` (zero open ports, strict `stderr` logging), `[McpServerTool]` annotations across all 8 MCP tools, `glama.json`, `deploy/glama.Dockerfile`, and SHA-256-compatible `.github/workflows/codeql.yml`.
- **SQLite `user_version = 2` Token-Savings Telemetry & Admin UI Card:** Added idempotent DB-First migration (`raw_bytes`, `returned_bytes` on `audit_entries`), `GET /admin/api/telemetry?days=30`, live SSE `TokenSavingsCard` in the Admin Console (`:5101`), and a 3-mode selector (`Built-In Pack` / `Custom Path` / `SilentSkip`) in `SdlcBundleModal`.

## [1.0.9] - 2026-12-25

### Changed
- **Utility-First Tailwind CSS v4 Refactor (`admin-ui/`, `website/`):** Migrated both the embedded Admin Console (`:5101`) and documentation site to utility-first Tailwind v4 styling.
- **Changelog & Anti-Pileup Navigation UX:** Moved changelog version tags into a sticky right sidebar on desktop with a searchable dropdown on mobile, and added anti-pileup caps plus keyboard navigation across pickers and chips.
- **SvelteKit 3 + Vite 8 Upgrade (`website/`):** Upgraded `website/` to SvelteKit 3, Vite 8, and `@sveltejs/adapter-static` v4 with `mdsvexModuleScriptFix()` for warning-free Svelte 5 builds (`0` audit vulnerabilities, `0` build warnings).
- **EN/ID Documentation Sync:** Updated and deduplicated bilingual documentation covering keyboard shortcuts, active process force-stop, Global Auto-Approve modes, High-Risk manifests, OS secret protection, 8.8 KB spill pagination, and troubleshooting.

## [1.0.8] - 2026-12-25

### Security
- **Atomic `0600` creation mode & fail-closed permissions on Unix (`UnixFileModeSecretProtector`):** Replaced post-write `File.SetUnixFileMode` + empty `catch { }` blocks in `src/Haspra.Security/SecretProtectors.cs` with atomic `FileStreamOptions.UnixCreateMode = 0600` (guarded by `!OperatingSystem.IsWindows()`), `Directory.CreateDirectory(dir, 0700)`, and fail-closed `File.SetUnixFileMode` re-enforcement to eliminate the umask race window when writing `secrets.dat` on Linux/macOS.

### Changed
- **Expanded automated test suite & `v1.0.8` release metadata sync:** Added regression test `UnixFileModeSecretProtector_WritesAtomically_AndEnforces0600OnUnix` in `tests/Haspra.Tests/AuthAndCliTests.cs` (expanding the automated suite to **632/632** passing tests) and synced `v1.0.8` version metadata (`HaspraVersion.FallbackVersion`, `admin-ui`, `website`, static demo) and the bilingual `/changelog` catalog.

## [1.0.7] - 2026-12-24

### Security
- **Disable untrusted `customVerifyCommands` in `verify_gate` preset (`SdlcGuardrailBridge`):** Automatically passes `--no-custom-commands` when invoking `scripts/verify-gate.mjs` via `run_checks(preset: "verify_gate")` and records `verify_gate:no_custom_commands` in `rulesChecked`, preventing target repositories from executing arbitrary commands defined in `.antigravity-sdlc.json` on remote MCP runs while remaining backward-compatible with older `verify-gate.mjs` scripts.
- **Classify `.antigravity-sdlc.json` as a High-Risk manifest in Gate 3 (`Gate3PolicyEvaluator`):** Added `.antigravity-sdlc.json` (case-insensitive) to `HighRiskManifestFileNames` so edits to per-repo guardrail configuration files are excluded from `Auto-Approve (Safe)` and `SessionRuleStore` fast-paths and always require explicit Gate 4 manual approval (`Approve Once`).

### Changed
- **Expanded automated test suite, specification & `v1.0.7` release metadata sync:** Added regression tests in `GuardrailAndProcessRunnerTests` and `Gate3And4ApprovalLoopBreakerTests` (expanding the automated suite to **631/631** passing tests), updated `docs/Haspra Specification.md`, and synced `v1.0.7` version metadata (`HaspraVersion.FallbackVersion`, `admin-ui`, `website`, static demo) and the bilingual `/changelog` catalog.

## [1.0.6] - 2026-12-22

### Security
- **Replace-semantics configuration binder (`HaspraOptionsBinder`, `HaspraHostEntryPoint`, `HaspraOptions`):** Introduced a dedicated two-pass configuration binder enforcing replace semantics on list options instead of .NET `ConfigurationBinder` list-append behavior:
  - Enforced replace semantics across `AllowedHosts`, `AllowedOrigins`, `AllowedAdminHosts`, `OAuth.AllowedRedirectUriPatterns`, `Workspaces`, and per-workspace `ProtectedBranches` so removing default entries in `config.json` takes effect at runtime instead of silently retaining defaults, and nested `"Haspra"` overrides flat root values cleanly without appending.
  - Enforced fail-closed handling for explicit empty arrays `[]` and whitespace-only arrays (including `AllowedAdminHosts`), while preserving default allowlists when keys are omitted, set to JSON `null`, or shadowed by non-array scalar environment variables (such as `ASPNETCORE_ALLOWEDHOSTS=*`).

### Fixed
- **Svelte 5 `each_key_duplicate` crashes & live SSE audit deduplication (`admin-ui/src/lib/`):** Eliminated duplicate keyed-loop crashes across `WorkspacesPanel`, `ApprovalQueue`, `WorkspaceModal`, and `AuditTerminal` using `dedupeStrings`, safe composite keys, and `AdminConsoleStore` deduplication by `entry.id` across `snapshot` and live SSE `audit_entry` events.
- **Legacy SQLite `protected_branches_json` hygiene & `config.json` reload normalization (`WorkspaceEntity`, `SetupWizardCommand`):** Transparently normalized and deduplicated legacy duplicate `protected_branches_json` rows on read in `WorkspaceEntity.GetProtectedBranches()` and normalized reloaded `config.json` lists in `SetupWizardCommand`.
- **Defensive native `<dialog>` close & initial loading placeholders (`admin-ui/src/lib/components/`):** Added defensive native `dialog.close()` handling across all 5 `<dialog>` modals (`WorkspaceModal`, `SdlcBundleModal`, `GeminiSkillModal`, `RevokeConfirmModal`, `SecretRevealModal`) and replaced initial `0` counter flashes with `...` placeholders while `store.state === null`.

### Changed
- **Dashboard panel fault isolation with `<svelte:boundary>` (`admin-ui/src/App.svelte`):** Isolated all 5 dashboard panels in independent `<svelte:boundary>` wrappers with per-panel retry UI and `console.error` diagnostics so a runtime failure in one panel never takes down the rest of the Admin Console.
- **Centralized default protected branches & explicit empty-list seeding (`WorkspaceSeedOptions`, `DbFirstSchemaInitializer`, `WorkspaceCrudSlices`, `SetupWizardCommand`):** Centralized `WorkspaceSeedOptions.DefaultProtectedBranches` (`["main", "master", "production"]`) across Core and CLI while respecting explicit empty `protectedBranches: []` arrays during workspace seeding.
- **Expanded automated test suite & `v1.0.6` release metadata sync:** Added regression tests across `HaspraOptionsBindingTests` and `AdminApiAndSseTests` (expanding the automated suite to **629/629** passing tests) and synced `v1.0.6` version metadata (`HaspraVersion.FallbackVersion`, `admin-ui`, `website`, static demo) and the bilingual `/changelog` catalog.

## [1.0.5] - 2026-12-22

### Changed
- **Embedded Admin UI (`:5101`) migrated to Vite 6 + Svelte 5 Runes + Tailwind CSS v4 (`admin-ui/`, `AdminApiEndpoints`, `Haspra.Host.csproj`):**
  - Ported the local Admin Console (Live Console, Workspaces & Security, all 5 native `<dialog>` modals, keyboard shortcuts `A`/`S`/`R`, desktop notifications, and theme persistence) to a typed Svelte 5 (`^5.63.0`, Runes & imperative `mount()`) + Tailwind CSS v4 + TypeScript codebase in `admin-ui/` with 1:1 visual/functional parity and zero breaking changes to `/admin/api/*` REST endpoints or `/admin/api/stream` SSE events.
  - Compiled deterministically into 3 `.gitignore`d embedded assets in `src/Haspra.Host/wwwroot/` (`index.html` with `crossorigin` stripped, `css/app.css`, `js/app.js`), untracked all 17 legacy `wwwroot/*` files from Git, preserved `<Content Remove="wwwroot\**" />` (zero loose `wwwroot/` in published bundles), and added the fail-fast `VerifyEmbeddedAdminUi` (`HASPRA001`) MSBuild target for fresh clones.
- **Release version bump & documentation sync (`v1.0.5`):** Updated `HaspraVersion.FallbackVersion`, `admin-ui` & `website` metadata (`package.json`, `package-lock.json`, `APP_VERSION`, static demo), build-from-source docs (`AGENTS.md`, `README.md`, `README.id.md`, `docs/Haspra Specification.md`, `docs/Haspra Prototype Documentation.md`), and the bilingual `/changelog` catalog to `v1.0.5`.

### Added
- **Single-build Admin UI CI & Release artifact pipeline (`.github/workflows/ci.yml`, `.github/workflows/release.yml`):** Added a SHA-256-compatible `build-admin-ui` job (`npm ci`, `npm run check`, `npm run build`, 3-file & zero-`crossorigin` check) uploading `admin-ui-wwwroot` to `.NET` `test` and `publish` jobs, added explicit Node.js 22 setup in `release.yml` `test`, and scoped the final `release` job with `pattern: haspra-*` so intermediate UI artifacts are never attached to GitHub Releases. All workflow actions remain 40-char commit-SHA pinned.

### Fixed
- **Svelte 5 `{@attach}` modal lifecycle, failed-`PUT` dropdown rollback & ring-buffer auto-scroll (`admin-ui/src/lib/`):** Wrapped reactive reads inside `untrack(...)` across all `<dialog>` attachments (`SdlcBundleModal`, `GeminiSkillModal`, `WorkspaceModal`, `SecretRevealModal`) so background SSE `store.state` updates and clipboard-fallback opens never trigger premature `dialog.close()`; added `<select>` value rollback on failed `PUT /admin/api/workspaces/{alias}` in `WorkspacesPanel`; and keyed `AuditTerminal` auto-scroll on head entry ID (`filteredLogs[0]?.id`) so live scrolling continues past the 200-entry ring buffer cap.

### Security
- **Embedded asset allowlist reduction & bundle hardening (`AdminApiEndpoints`, `EmbeddedAdminUiTests`):** Shrunk `EmbeddedAdminAssetCatalog` on `:5101` to 2 explicit assets (`css/app.css`, `js/app.js`) rejecting legacy asset paths with `404`, switched per-boot CSP `<script nonce>` injection to `/admin/assets/js/app.js`, and enforced zero `crossorigin`/inline `<script>`/`{@html}`/`innerHTML`/external CDN or network URLs across compiled assets (**616/616** xUnit tests passing).

## [1.0.4] - 2026-12-21

### Added
- **Bundle-agnostic MCP `ServerInstructions` & dynamic SDLC catalog discovery (`HaspraHostEntryPoint`, `HaspraMcpTools`, `LoadSdlcContextSlice`, `SdlcBundleLayoutResolver`):**
  - Published bundle-agnostic `ServerInstructions` during MCP `initialize` guiding remote clients to discover workspaces via `list_workspaces`, navigate within the 8.8 KB UTF-8 budget (`batch_search` -> `quick_outline` -> `read_slices`), and inspect any linked SDLC bundle dynamically without hardcoded filenames or local paths.
  - Extended `load_sdlc_context` with `category: "catalog"` (optional `name`) backed by `SdlcBundleLayoutResolver.DiscoverContextCatalog`, returning sorted, case-insensitively deduplicated `agents`, `rules`, `skills`, and `hasVerifyGate` across flat, monorepo, and installed layouts with 8.8 KB UTF-8 inline budget + `spillId` pagination (`silent_skip` when unconfigured).
- **Offline embedded Gemini Web Skill onboarding (`docs/skills/haspra-workspace-lead.md`, `EmbeddedSkillTemplateProvider`, `AdminApiEndpoints`, Admin UI `:5101`):**
  - Added canonical bundle-agnostic skill template (`haspra-workspace-lead.md`) embedded directly into `Haspra.Host` as an offline `EmbeddedResource` (zero loose files in release bundles) and served via localhost-only `GET /admin/api/settings/gemini-skill` (`404` on `:5100`, `403` on `Sec-Fetch-Site: cross-site`, `Cache-Control: no-store`, `CORP: same-origin`).
  - Added 1-click **Copy Skill** (with automatic modal highlight fallback when Clipboard API is unavailable) and **Preview** modal (`#dlg-gemini-skill`, with copy-button loading guard) on the **Gemini Web OAuth 2.1 Connector** card in `:5101`.
- **Expanded security & onboarding test coverage + local Gitleaks hygiene:** Added 12 xUnit tests across `ReadOnlyToolsAndSpillTests`, `PathAndSecretGuardTests`, `DualPortAndAuthTests`, `AdminApiAndSseTests`, and `EmbeddedAdminUiTests` (total suite: **616/616 passing**), plus `.gitleaks.toml` for clean `--no-git` local secret scans.

### Security
- **Defense-in-depth `OutputRedactor` ReDoS & fail-closed timeout hardening (`OutputRedactor`):** Replaced redundant `RegexOptions.Compiled` across all 4 `[GeneratedRegex]` patterns with `RegexOptions.CultureInvariant` and `matchTimeoutMilliseconds: 2000`, made `AuthBearerRegex` whitespace atomic, bounded private key header labels (`[A-Z0-9 ]{0,40}`) and body scans (`(?:(?!-----BEGIN )[\s\S]){0,65536}?`) to guarantee linear O(N) scanning without O(N^2) backtracking on repeated unclosed headers, and caught `RegexMatchTimeoutException` fail-closed returning `"[REDACTED]"`.
- **Bounded `.gitignore` parsing & zero-JIT dynamic rules (`NestedGitIgnoreMatcher`):** Replaced unbounded `File.ReadAllLines` with chunked bounded streaming (`MaxGitIgnoreFileBytes = 256 KiB` pre-check + streaming cap), capped total compiled rules at `MaxRulesPerWorkspace = 4,000` with accurate loaded `FileCount`, removed `RegexOptions.Compiled` from dynamic per-rule regexes to eliminate IL/JIT bloat, and collapsed `***+` -> `**` in `BuildRegex`.
- **Catalog root guard, canonical secret filtering & bounded SDLC markdown reads (`LoadSdlcContextSlice`, `SdlcBundleLayoutResolver`):** Enforced `pathGuard.ValidateWorkspaceRootPath` in `HandleCatalogAsync` (Gate 2 parity with `agent`/`rule`/`skill`), added `IsContainedNonSecretFile` to re-check `isSecretRelativePath` against canonical relative paths after internal symlink/junction resolution, and replaced unbounded `File.ReadAllTextAsync` with streaming `ReadBoundedUtf8TextAsync` capped at `SpillCache.MaxFileBytes` (returning `PAYLOAD_TOO_LARGE`, Gate 5).

### Changed
- **Bilingual documentation sync & release version bump (`v1.0.4`):** Updated EN/ID docs (`README.md`, `README.id.md`, `docs/Haspra Specification.md`, `docs/{en,id}/installation-and-usage.md`, website docs), `HaspraVersion.FallbackVersion`, website metadata (`APP_VERSION`, `package.json`, static demo), and the bilingual `/changelog` catalog to `v1.0.4`.

## [1.0.3] - 2026-12-20

### Security
- **Outline extractor ReDoS & unbounded read hardening (`OutlineExtractor`):**
  - Rewrote all 9 `[GeneratedRegex]` patterns with `RegexOptions.CultureInvariant`, `matchTimeoutMilliseconds: 100`, atomic whitespace groups (`(?>[ \t]*)` / `(?>[ \t]+)`), and non-backtracking C# modifier/return-type matching to eliminate catastrophic backtracking on whitespace-heavy lines while preserving interface methods, generic comma return types, and `partial` declarations (with statement-keyword false-positive guards).
  - Routed every match through `TryMatchSafe` (`MaxRegexLineChars = 4,096` guard + fail-closed `RegexMatchTimeoutException` catch) and replaced unbounded `File.ReadAllLinesAsync` with surrogate-pair-safe, UTF-8 byte-bounded chunked streaming (`ReadBoundedLinesAsync`, default `2 MiB` cap, `MaxOutlineLineChars = 32,768`).
- **GitHub Actions supply-chain commit SHA pinning (`.github/workflows/ci.yml`, `release.yml`, `pages.yml`):** Pinned all 12 `uses:` references (8 unique actions, including `softprops/action-gh-release` under `contents: write`) to verified 40-char commit SHAs resolved live from upstream tags with trailing patch-version comments (`# vX.Y.Z`).

### Fixed
- **Chunked streaming & cumulative byte budget for `read_slices` (`ReadSlicesSlice`):** Replaced `StreamReader.ReadLineAsync` + `List<string>` accumulation with a `char[4096]` chunked UTF-8 streaming reader (surrogate-pair safe, exact `\r`/`\n`/`\r\n`/EOF fidelity, zero-allocation skip outside `[startLine..endLine]`) capped cumulatively across multi-slice batches at `SpillCache.MaxFileBytes` (default `2 MiB`) to prevent OOM spikes on huge single-line minified files while preserving unconditional Gate 2 path, existence, and binary checks on every slice.
- **Bounded streaming TOCTOU verification (`AtomicEditEngine`):** Replaced unbounded `File.ReadAllBytesAsync` in `CommitAsync` Phase 1 and `ReadUtf8FileForEditAsync` with streaming bounded `ComputeBoundedFileSha256Async` (`IncrementalHash(SHA256)`, 8 KiB buffer) and `ReadBoundedFileBytesAsync`, failing fast with `ConflictModifiedOnDisk` (`retryable: true`) / `PayloadTooLarge` if a target file grows beyond `MaxEditFileBytes` (`2 MiB`) on disk.

### Added
- **Availability & TOCTOU regression tests:** Added 7 xUnit tests across `ReadOnlyToolsAndSpillTests` and `AtomicEditEngineTests` (total suite: **604/604 passing**), covering `OutlineExtractor` ReDoS resilience, bounded prefix extraction, C# symbol accuracy, `ReadSlices` CRLF/LF/surrogate chunk boundaries, single-line minified OOM cap, cumulative multi-slice cap with Gate 2 enforcement, and oversized TOCTOU conflict detection.

### Changed
- **Release version bump (`v1.0.3`):** Updated `HaspraVersion.FallbackVersion`, website metadata (`APP_VERSION`, `package.json`, static demo), and the bilingual `/changelog` catalog to `v1.0.3`.

## [1.0.2] - 2026-12-20

### Security
- **Gate 2 strict `git status` flag allowlist (`SdlcGuardrailBridge`):** Enforced an Ordinal allowlist (`AllowedGitStatusReadOnlyFlags` plus short bundles of `s`/`b`/`z`) before `--` in `ValidateGitReadOnlyArgs`, blocking `-v`, `-vv`, `--verbose`, `-sv`, `-uv`, and unknown flags so `run_checks` cannot dump Hard Secret Denylist diffs or trigger untrusted `diff.<driver>.textconv` commands.
- **Git defensive flags parity in `run_checks` (`ControlledProcessRunner`):** Prepended `GitContextService.BuildSafeGitArguments` (`--no-pager`, `-c core.fsmonitor=false`, `-c diff.external=`) automatically for `git` and `git.exe` invocations in `ResolveExecutableAndArguments`.
- **Unconditional Gate 2 workspace root guard (`SecurityGateBehavior`):** Validated `pathGuard.ValidateWorkspaceRootPath(workspace.RootPath)` unconditionally on every workspace-targeted MCP request — including empty-`TargetRelativePaths` queries (`batch_search` / `git_status_diff` with `path: null`) — blocking repointed symlinks or legacy invalid rows.
- **Canonical workspace `root_path` persistence (`DbFirstSchemaInitializer`, `WorkspaceCrudSlices`, `CliCommandHandler`):** Persisted `guard.ResolvedFullPath ?? Path.GetFullPath(...)` across initial seed, workspace create/update, and `check-config`, and added idempotent `CanonicalizeExistingWorkspacesAsync` on startup to normalize valid pre-existing symlink/junction rows on upgrade without crashing on invalid legacy rows.

### Fixed
- **Bounded guardrail stream lifecycle & Linux `EPIPE` resilience (`SdlcGuardrailBridge`):**
  - Replaced unbounded `ReadToEndAsync()` in `InvokeSdlcGuardrailsScriptAsync` with `ReadBoundedStreamAsync` (`MaxGuardrailStreamBytes = 64 KiB`), carrying trailing UTF-16 high surrogates across 4096-char chunk boundaries, draining streams to EOF to avoid pipe deadlock, failing closed (`GuardrailUnavailable`) on oversized stdout, and tagging truncated redacted stderr logs (`[truncated at 64 KiB]`).
  - Added non-cancellation `IOException` (`EPIPE`) handling on stdin write/flush/close for fast-exiting Linux child processes and observed `stdoutTask`/`stderrTask` cleanup before `proc.Dispose()` to prevent `UnobservedTaskException` races on timeout/cancellation.

### Added
- **SHA-256 compatible PR & `main` CI workflow (`.github/workflows/ci.yml`):** Added automated `pull_request`, `push` (`main`), and `workflow_dispatch` CI checks (`Build & Test (ubuntu-latest)`, `Build & Test (windows-latest)`, `Website Check`) using `git init --object-format=sha256` checkout with strict `EXPECTED_SHA` verification, explicit Node 22 & .NET 10 setup, job timeouts, and PR-only concurrency cancellation.
- **Expanded security & persistence test coverage:** Added 30 regression and integration tests across `GuardrailAndProcessRunnerTests` and `MediatorAndDatabaseTests` (total suite: **597/597 passing**), covering `git status` flag allowlist/blocklist, negative-control `core.fsmonitor` blocking, 64 KiB / surrogate-boundary stream caps, fast-exit `EPIPE` & timeout cleanup, symlink/junction canonicalization across seed/create/update/upgrade, empty-path `SecurityGateBehavior` rejection, and file/dangling symlink rejection (`<InternalsVisibleTo Include="Haspra.Tests" />` added to `Haspra.Security.csproj`).

### Changed
- **Release version bump (`v1.0.2`):** Updated `HaspraVersion.FallbackVersion`, website metadata (`APP_VERSION`, `package.json`, static demo), and the bilingual `/changelog` catalog to `v1.0.2`.

## [1.0.1] - 2026-12-20

### Security
- **Git read-only command execution hardening (`GitContextService`):** Enforced global `--no-pager`, `-c core.fsmonitor=false`, and `-c diff.external=` on all Git invocations, plus `--no-ext-diff --no-textconv` on diff modes (`diff_unstaged`, `diff_staged`, `diff_stat`) to prevent untrusted `.git/config` or `.gitattributes` entries from executing external commands during read-only `git_status_diff` or branch checks.
- **Regex ReDoS & JIT leak protection (`CodeSearchEngine`, `NestedGitIgnoreMatcher`, `OAuth21Service`):**
  - Removed per-request `RegexOptions.Compiled` in `CodeSearchEngine` (`GlobToRegex` and `ExecuteManagedFallbackSearch`), collapsed redundant `***+` runs in globs, added a `100ms` timeout on glob matching, and made `ExecuteManagedFallbackSearch` abort the entire parallel scan fail-closed (`loopState.Stop()`) on `RegexMatchTimeoutException`.
  - Added a `100ms` match timeout with fail-closed `RegexMatchTimeoutException` handling in `NestedGitIgnoreMatcher`.
  - Collapsed repeated `**` wildcards and enforced a `100ms` timeout with fail-closed rejection in `OAuth21Service.MatchesRedirectPattern`.
- **Trusted proxy check for `X-Forwarded-Proto` (`HaspraMcpBearerAuthenticationHandler`, `OAuthEndpoints`):** Added `IsSecureRequest(HttpContext)` so `X-Forwarded-Proto: https` is honored only when the direct TCP peer is loopback (matching `ForwardedHeadersOptions.KnownProxies`), preventing spoofed external headers from influencing OAuth cookie flags.
- **Zero raw exception / secret leakage in logs and tool errors:** Scrubbed `ex.GetBaseException().Message` (and guardrail `stderr`) via `IOutputRedactor` and stopped passing raw `Exception` instances to error/warning loggers across `ControlledProcessRunner`, `AtomicEditEngine` (commit & rollback), `AuditBehavior`, `LoopBreaker`, `OAuth21Service`, `SecretsFileWatcherHostedService`, and `SdlcGuardrailBridge` — preserving inner root-cause diagnosability (e.g. SQLite errors inside `DbUpdateException`) without exposing tokens.

### Fixed
- **Bounded process I/O & UTF-8 decoding (`CodeSearchEngine`, `GitContextService`):**
  - Replaced unbounded `ReadToEndAsync()` with bounded streaming UTF-8 readers (`MaxCapturedOutputBytes` / `MaxRipgrepCaptureBytes` default 2 MiB, `MaxRipgrepLineChars` 32,768 chars, `64 KiB` stderr cap) and explicit `Encoding.UTF8` stdio streams to prevent OOM spikes and Windows codepage mojibake.
  - Replaced unbounded `File.ReadAllLines()` in `CodeSearchEngine.ExecuteManagedFallbackSearch` with bounded line streaming (`ReadBoundedFileLines`).
  - Added bounded `WaitForExitAsync(1s)` reaping after `proc.Kill(entireProcessTree: true)` in both `CodeSearchEngine` and `GitContextService` to prevent lingering Windows handles / POSIX zombies on early stop or timeout.

### Changed
- **Repository hygiene (`.gitignore`):** Ignored local demo workspace `video-studio/` and legacy untracked `docs/Haspra Installation & Usage Guide.md`.
- **Test coverage:** Added 12 security and reliability regression tests across `ReadOnlyToolsAndSpillTests`, `GuardrailAndProcessRunnerTests`, and `OAuth21AndTokenRotationTests` (total suite: **567/567 passing**).

## [1.0.0] - 2026-12-19

### Added
- Initial public open-source release under Apache 2.0 (`v1.0.0`).
- Dual-port local MCP & Admin daemon (`:5100` MCP + OAuth 2.1 + `/healthz`, `:5101` localhost-only embedded Admin Dashboard UI with CSRF nonce and strict CSP).
- 5-Gate security pipeline (Gate 1 Auth & Validation, Gate 2 `WorkspacePathGuard` + `.git` lock + Hard Secret Denylist, Gate 3 Loop Breaker & Session Rules, Gate 4 Local Manual Approval via SSE, Gate 5 Atomic Edits + Controlled Process Runner + Spill Cache + SQLite WAL Audit Log).
- Cross-platform self-contained packaging (`win-x64` AV-clean unpacked bundle with native `WinExe` `haspraw.exe` + `EventWaitHandle` shutdown; `linux-x64`, `osx-arm64`, `osx-x64` single-file binaries) with SHA-256 verified installers and `haspra update`.
- Bilingual documentation website (`EN` / `ID`) with SEO metadata, OG preview, and responsive mobile Admin UI.

[1.1.6]: https://github.com/kevinap29/haspra/compare/v1.1.5...v1.1.6
[1.1.5]: https://github.com/kevinap29/haspra/compare/v1.1.4...v1.1.5
[1.1.4]: https://github.com/kevinap29/haspra/compare/v1.1.3...v1.1.4
[1.1.3]: https://github.com/kevinap29/haspra/compare/v1.1.2...v1.1.3
[1.1.2]: https://github.com/kevinap29/haspra/compare/v1.1.1...v1.1.2
[1.1.1]: https://github.com/kevinap29/haspra/compare/v1.1.0...v1.1.1
[1.1.0]: https://github.com/kevinap29/haspra/compare/v1.0.9...v1.1.0
[1.0.9]: https://github.com/kevinap29/haspra/compare/v1.0.8...v1.0.9
[1.0.8]: https://github.com/kevinap29/haspra/compare/v1.0.7...v1.0.8
[1.0.7]: https://github.com/kevinap29/haspra/compare/v1.0.6...v1.0.7
[1.0.6]: https://github.com/kevinap29/haspra/compare/v1.0.5...v1.0.6
[1.0.5]: https://github.com/kevinap29/haspra/compare/v1.0.4...v1.0.5
[1.0.4]: https://github.com/kevinap29/haspra/compare/v1.0.3...v1.0.4
[1.0.3]: https://github.com/kevinap29/haspra/compare/v1.0.2...v1.0.3
[1.0.2]: https://github.com/kevinap29/haspra/compare/v1.0.1...v1.0.2
[1.0.1]: https://github.com/kevinap29/haspra/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/kevinap29/haspra/releases/tag/v1.0.0
