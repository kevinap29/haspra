# Contributing to Haspra

Thank you for your interest in contributing to **Haspra**!

## Development Prerequisites
- `.NET 10 SDK`
- `Node.js 22+` (for `admin-ui/` and `website/`)
- `ripgrep` (`rg`) optional on `PATH` for fast `batch_search`

## Architecture & Security Rules
1. **Strict DB-First SQLite:** Schema changes belong in idempotent SQL inside `src/Haspra.Core/Data/Sql/schema.sql` and `DbFirstSchemaInitializer.cs`. Never use EF Core Code-First migrations (`dotnet ef migrations`).
2. **Non-Overridable 5-Gate Security Pipeline:** Keep Gate 1–5 boundaries intact (`DualPortSecurityMiddleware`, `WorkspacePathGuard`, Hard Secret Denylist, `SdlcGuardrailBridge`, `Gate3PolicyEvaluator`, `LoopBreaker`, `AtomicEditEngine`, and `OutputRedactor`).
3. **Options Binder Replace Semantics:** Any new `List<T>` property with non-empty defaults on `HaspraOptions` must be wired into both `HaspraOptionsBinder.ApplySection` and `HaspraOptions.Normalize()`.
4. **Windows AV/EDR Hygiene:** Never introduce `conhost.exe --headless`, hidden `schtasks` XML (`<Hidden>true</Hidden>`), P/Invoke process-killing patterns, or download-and-execute cradles. Keep `haspraw.exe` (`WinExe`) and cooperative `EventWaitHandle` shutdown intact.
5. **Embedded Admin UI (`admin-ui/` -> `src/Haspra.Host/wwwroot/`):** Svelte 5 runes + Tailwind CSS v4, zero `{@html}`, zero `innerHTML`, zero external CDN/network URLs, and always rebuild `admin-ui/` before `dotnet test` so `EmbeddedAdminUiTests` verifies the fresh bundle.
6. **Bilingual Docs Website (`website/`):** SvelteKit 3 + Svelte 5 + Tailwind CSS v4 + `@sveltejs/adapter-static`. Keep EN and ID documentation in parity.

## Local Verification Checklist

Run all checks before opening a pull request:

```powershell
npm --prefix admin-ui run check
npm --prefix admin-ui run build
npm --prefix website run check
npm --prefix website run build
dotnet build Haspra.slnx -c Release
dotnet test Haspra.slnx -c Release --no-build
```

## Pull Request Guidelines
- Always branch off `main` (`feat/<slug>`, `fix/<slug>`, `chore/<slug>`); direct pushes to `main` are blocked.
- Add or update xUnit regression tests under `tests/Haspra.Tests/` for every bug fix or behavior change.
- Update relevant documentation (`README.md`, `README.id.md`, `docs/`, `website/`, and `CHANGELOG.md`) when behavior, CLI flags, or configuration options change.
