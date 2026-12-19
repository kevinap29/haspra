# Changelog

All notable changes to **Haspra** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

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

[1.0.1]: https://github.com/kevinap29/haspra/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/kevinap29/haspra/releases/tag/v1.0.0
