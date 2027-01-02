---
name: frontend-mobile-patterns
description: Implementation patterns for SvelteKit (Svelte 4 vs 5, routing, SSR/API routes) and .NET MAUI Hybrid Blazor (lifecycle, BlazorWebView, JS Interop, Windows target builds). Use when building or modifying UI in SvelteKit or .NET MAUI Hybrid Blazor.
---

# Frontend & Cross-Platform Mobile Patterns

## 1. SvelteKit (TypeScript + Tailwind CSS)
- **Detect Svelte Version:** Check `package.json` before writing components:
  - **Svelte 5:** Use runes (`$state`, `$derived`, `$effect`, `$props`).
  - **Svelte 4:** Use `export let`, `$:`, `onMount`/`onDestroy`.
  - **FORBIDDEN:** Mixing Svelte 4 and Svelte 5 syntax within a single component.
- **Routing & Server Scope:** Handle `.svelte`, `+layout.svelte`, `+page.ts`, `+page.server.ts`, `+server.ts`, matching the adapter in `vite.config.*` (SvelteKit 3+) or legacy `svelte.config.*` (SvelteKit v2; always confirm via glob before reading).
- **Docs & Autofixer (Capability/Gateway-Aware):** Use Svelte MCP tools (`list-sections`, `get-documentation`, `svelte-autofixer`, direct or via `muara` gateway including `*__svelte-autofixer`), Context7 (`resolve-library-id` & `query-docs`, direct or via `muara`), Microsoft Learn Docs MCP (`microsoft_docs_search` for MAUI/Blazor), `modern-web-guidance` skill for modern HTML/CSS/DOM APIs, and optional `mobbin` when redesigning/matching UI screens (Silent Skip if absent).

## 2. .NET MAUI Hybrid Blazor (Android / Desktop)
- **Components & Host Scope:** Handle `.razor`, `@code`/code-behind, `EditForm` validation, `MauiProgram.cs`, `BlazorWebView`, local DI services, JS Interop, and Android/Desktop safe areas.
- **Lifecycle & Cleanup:** Use `OnInitializedAsync`, `OnParametersSetAsync`, `StateHasChanged`, and implement `IDisposable`/`IAsyncDisposable` to clean up timers, event listeners, and subscriptions.
- **Windows Sandbox Build Verification:** If Android SDK workloads are missing in sandbox, build against the Windows target framework in `.csproj` (e.g., `dotnet build -f net8.0-windows10...` or `-f net10.0-windows10...`) and report the exact built target framework.
- **Docs:** Use Microsoft Learn Docs MCP (`microsoft_docs_search`, `microsoft_docs_fetch`, `microsoft_code_sample_search`, direct or via `muara`) and `context7` / `context7_context7` MCP (`resolve-library-id` & `query-docs`) for official `.NET MAUI` / `Blazor` references when available (Silent Skip if absent).

## 3. UI Standards, Contracts & Cleanliness
- **Pragmatic KISS Dropdown Policy (`UI_STANDARDS.md`):** Follow `UI_STANDARDS.md` (dual-mode: read `~/.gemini/config/plugins/haspra-sdlc/rules/UI_STANDARDS.md` when installed locally via `haspra clients sync`, or call `load_sdlc_context("rule", "UI_STANDARDS")` over Haspra MCP; fallback: `~/.gemini/config/plugins/antigravity-sdlc/rules/UI_STANDARDS.md` or `plugins/antigravity-sdlc/rules/UI_STANDARDS.md`) honoring `.antigravity-sdlc.json` / `AGENTS.md` `dropdownPolicy` (`strict` | `relaxed` | `off`): native `<select>` or radio/segmented controls are allowed for small static sets (`<= 7`), searchable dropdowns are recommended for medium static lists (`8–15`), and dynamic/API/master-data or large static lists (`> 15`) require a custom searchable debounced (`250–300ms`, properly disposed on unmount/`IDisposable`) dropdown with click-outside, Escape/keyboard nav, empty state, and ARIA.
- **UX States & Accessibility:** Handle **loading**, **empty**, and **error** states, prevent double-submit during async actions, add `aria-label` on icon buttons, label forms, and maintain Light/Dark Mode contrast.
- **DTO Contract Sync:** Match property names, JSON casing, data types, and nullability 100% with the backend.
- **No Hardcoding:** Centralize constants per project convention (`constants.ts` in SvelteKit or existing constant class/`[Name]Constant.cs` in Blazor).
- **Composition, ISP & SRP:** Decompose via **Composition over Inheritance** (avoid god-props or cross-domain boolean flags; use **Inline & Split** when needed). Keep pure formatting/state logic separate from DOM/API calls.
