# Security Policy

## Supported Versions

| Version | Supported |
| :--- | :---: |
| `1.1.x` | :white_check_mark: |
| `< 1.1.0` | :x: |

## Reporting a Vulnerability

**Please do not report security vulnerabilities through public GitHub issues, discussions, or pull requests.**

Instead, please report them privately via **GitHub Security Advisories**:

- Go to **https://github.com/kevinap29/haspra/security/advisories/new** and submit a private vulnerability report.

Include as much of the following as possible to help us reproduce and triage quickly:
- Affected component or security gate (e.g., Gate 1 OAuth 2.1 / PAT auth, Gate 2 `WorkspacePathGuard` / Hard Secret Denylist / `SdlcGuardrailBridge`, Gate 3 `SessionRuleStore` / `LoopBreaker`, Gate 4 Admin UI `:5101` CSRF/CSP, Gate 5 `AtomicEditEngine` / `ControlledProcessRunner`, `--stdio`, or self-updater/installers)
- Haspra version (`haspra --version`) or commit SHA, plus OS and architecture
- Clear reproduction steps or proof-of-concept description
- Potential impact and any suggested remediation

### Response Timeline
- **Acknowledgment:** within **72 hours**
- **Triage & Severity Assessment:** within **7 days**
- **Fix & Coordinated Disclosure:** prioritized by severity (Critical/High targeted within 7–14 days). We follow responsible disclosure and will credit reporters in the security advisory and release notes unless you prefer to remain anonymous.

## Security Architecture & Deployment Recommendations

When running Haspra on a workstation or VPS:
1. **Strict Port Separation:** Only expose port `:5100` (MCP + OAuth 2.1) through your TLS-terminating reverse proxy or Cloudflare Named Tunnel. Never expose Admin Console port `:5101` beyond `127.0.0.1`.
2. **Explicit Host & Redirect Allowlists:** Scope `AllowedHosts`, `PublicMcpUrl`, and `OAuth.AllowedRedirectUriPatterns` strictly to the domains and clients you actively use.
3. **Human-in-the-Loop Supervision:** Keep Global Auto-Approve set to `OFF` or `Safe` for untrusted repositories, and mark sensitive workspaces as `AlwaysAsk` or `ReadOnly`.
4. **Secret Hygiene:** Never commit `secrets.dat`, `config.json` tokens, or raw `haspra_live_*` / `haspra_secret_*` / `haspra_at_*` credentials into repositories or public issue logs.
