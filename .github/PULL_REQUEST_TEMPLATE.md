## Summary

<!-- Briefly describe what this PR changes and why. -->

## Type of Change

- [ ] Bug fix (non-breaking change fixing an issue)
- [ ] New feature or CLI / client sync enhancement
- [ ] Security hardening (Gate 1–5, OAuth 2.1, path guard, redaction, or guardrails)
- [ ] Admin UI (`admin-ui/`) or documentation/website update (`docs/`, `README*.md`, `website/`)
- [ ] CI / build / packaging / dependency update

## Related Issue

<!-- Reference the related issue if applicable, e.g. Closes #123 -->

## Verification Checklist

- [ ] `npm --prefix admin-ui run check && npm --prefix admin-ui run build` succeeds (if `admin-ui/` touched)
- [ ] `npm --prefix website run check && npm --prefix website run build` succeeds (if `website/` touched)
- [ ] `dotnet build Haspra.slnx` succeeds with zero warnings/errors
- [ ] `dotnet test Haspra.slnx --no-build` passes with zero failures
- [ ] Schema changes (if any) use idempotent DB-first SQL in `schema.sql` / `DbFirstSchemaInitializer.cs` only (no EF Core Code-First migrations)
- [ ] Zero raw `ex.Message` leaks, plaintext tokens, or Windows AV/EDR-hostile patterns introduced
- [ ] User-facing docs (`README*.md`, `docs/`, `website/`, `CHANGELOG.md`) updated if applicable
