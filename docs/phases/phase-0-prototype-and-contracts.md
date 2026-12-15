# Fase 0 — Architecture Spec Lock, OAuth 2.1 Design & Interactive UI Prototype

- **Status:** **Selesai — Approved**
- **Dokumen Induk:** [Haspra Specification.md](file:///d:/Kevin/www/haspra/docs/Haspra%20Specification.md) · [Haspra Prototype Documentation.md](file:///d:/Kevin/www/haspra/docs/Haspra%20Prototype%20Documentation.md)
- **Artefak Prototype Final:** [haspra-dashboard-v2.html](file:///d:/Kevin/www/haspra/_prototypes/haspra-dashboard-v2.html)

---

## 1. Tujuan & Scope Fase 0
Mengunci seluruh keputusan arsitektur *high-blast-radius*, kontrak API/DTO/SSE, skema SQLite DB-First, mekanisme keamanan Gate 1–5 + Built-In OAuth 2.1 (Gemini Web), identitas visual, serta memvalidasi pengalaman pengguna melalui prototype interaktif 100% offline sebelum menyentuh satu baris kode backend `.NET 10`.

---

## 2. Deliverables yang Sudah Dikunci
1. **Master Architecture Spec (`docs/Haspra Specification.md`):**
   - Dual-port Kestrel (`127.0.0.1:5100` MCP + Built-In OAuth 2.1 vs `127.0.0.1:5101` Admin Localhost-Only Anti-DNS-Rebinding/CSRF/Zero-CORS/Strict-CSP).
   - 4-project solution (`Haspra.Host`, `Haspra.Core`, `Haspra.Security`, `Haspra.Execution`) + `Haspra.Tests`, zero circular dependency.
   - **VSA + Custom CQRS Mediator** (`LoggingBehavior` → `ValidationBehavior`/FluentValidation → `SecurityGateBehavior` → `AuditBehavior`), **Typed `Result<T>` / `HaspraError`**, **`Microsoft.Extensions.Logging`**.
   - **Hybrid Persistence:** SQLite WAL + EF Core (`AddDbContextFactory` + `DbConnectionInterceptor` PRAGMAs + idempotent DB-First `Sql/schema.sql`, tanpa EF Code-First migrations), `secrets.dat` (DPAPI / `0600`), `config.json` bootstrap, dan session/queue in-memory.
   - Kontrak kanonik **8 MCP Tools**, **18 endpoint Admin API** (`GET /state`, `GET /stream`, approvals, session rules, controls, processes, workspaces CRUD, OAuth 2.1 & Static PAT rotation/revocation, audit query/export), **10 SSE events**, dan kontrak empiris `sdlc-guardrails.mjs` / `verify-gate.mjs` dual-layout.
   - **Cross-OS Packaging Matrix:** Self-Contained Single-File (`PublishSingleFile=true`, `IncludeNativeLibrariesForSelfExtract=true`) untuk `win-x64`, `linux-x64`, `osx-arm64`, dan `osx-x64`.
2. **UI/UX Spec & Branding (`docs/Haspra Prototype Documentation.md`):**
   - Bahasa default UI **English (`<html lang="en">`)**.
   - Logo mekanis **Opsi B — Hinged Hasp & Staple** (header, favicon `data:image/svg+xml`, empty state).
   - 100% offline & strict-CSP ready (`<meta name="haspra-mode">`, `<meta name="haspra-csrf">`, zero CDN).
3. **Interactive Prototype ([haspra-dashboard-v2.html](file:///d:/Kevin/www/haspra/_prototypes/haspra-dashboard-v2.html)):**
   - 18 method parity (`LiveHaspraClient` ↔ `MockHaspraClient`) + 10 SSE events.
   - 8 skenario simulator (`+ Read-Only Burst`, `+ Queue Edit Diff`, `+ Queue CLI Check`, `+ Queue Delete File`, `+ Trigger Guardrail Block`, `+ Trigger Loop Breaker`, `+ OAuth Connect`, `Fast-Forward Timer (5s)`) + OS toggle (`win-x64` ↔ `linux-x64`).
   - Sliding-window Loop Breaker 60s (`> 10` mutasi memutus Auto-Approve ke `OFF` & melempar request ke antrean manual).
   - Bebas false-positive AV (`FORBIDDEN_LITERALS=0`), `EXTERNAL_HTTP_TAGS=0`, `INNERHTML_ASSIGNMENTS=0`, `NODE_CHECK=0`.
4. **Repo Hygiene:** [.gitignore](file:///d:/Kevin/www/haspra/.gitignore) & [.antigravityignore](file:///d:/Kevin/www/haspra/.antigravityignore).

---

## 3. Definition of Done (Terpenuhi)
- [x] Prototype diverifikasi langsung di browser (Dark/Light toggle, banner & dismissal, Auto-Approve `OFF`/`Safe`/`Full`, Loop Breaker `> 10/60s`, OAuth 2.1 local approval, Workspace CRUD, Token/Secret Rotation).
- [x] Seluruh kontrak API, DTO, SSE, dan error codes tersinkronisasi 1:1 antara spec, prototype docs, dan prototype HTML.
- [x] Siap lanjut ke [Fase 1 — Foundation, Security Boundary & Read-Only Tools](file:///d:/Kevin/www/haspra/docs/phases/phase-1-foundation-security-readonly.md).
