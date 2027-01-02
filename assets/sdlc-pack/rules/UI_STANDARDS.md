# UI Standards (Single Source of Truth)

Canonical UI/UX, dropdown, accessibility, and DOM safety standards for all UI-facing agents (`ui-prototyper`, `frontend-mobile`, `webforms-legacy`, `fullstack-engineer`, `pr-fixer`, `qa-auditor`) across `.html`, `.svelte`, `.razor`, `.aspx`, `.ascx`, and modern JS/TS UI frameworks.

## 1. Pragmatic KISS Dropdown Policy
- **Dynamic / API-Backed / Master-Data or Large Static Lists (`> 15` options):** ALWAYS build or reuse a **custom searchable dropdown** with an internal search `<input>`, **debounced** filtering/querying (`250–300ms`, properly disposed on unmount/`IDisposable`), click-outside close, Escape/keyboard navigation, empty state, and ARIA attributes (`[CRITICAL]` in QA under `strict`).
- **Medium Static Lists (`8–15` options, e.g., months/years or mobile native pickers):** Searchable dropdown is recommended (`[WARNING]` in QA under `strict` if plain native `<select>` is used).
- **Small Static Option Sets (`<= 7` items, e.g., Status, Sort, Page Size):** Native `<select>` or radio/segmented control is allowed (KISS).

## 2. Per-Repo Opt-Out (`dropdownPolicy`)
Configure per-repo policy in `.antigravity-sdlc.json` (`"preset": "third-party-relaxed"` or `"dropdownPolicy": "strict" | "relaxed" | "off"`) or inline in `AGENTS.md` (`<!-- antigravity-sdlc: dropdownPolicy=relaxed -->`):
- **`strict` (default):** `> 15` / dynamic native `<select>` -> `[CRITICAL]`; `8–15` -> `[WARNING]`; `<= 7` allowed.
- **`relaxed`:** Downgrades `> 15` / dynamic native `<select>` to `[WARNING]`.
- **`off`:** Skips the searchable-dropdown check entirely.

## 3. Third-Party UI Library Pragmatic Fallback (`Lane 1` / `Lane 2` & `pr-fixer`)
When editing UI in a repo that clearly uses a third-party UI component library (`shadcn`, `bits-ui`, `melt-ui`, `MudBlazor`, `Radix`, `@mui/material`, `antd`, `@chakra-ui`, `primevue`, `daisyui`, `flowbite`, `react-select`, `select2`, `@headlessui`, `Radzen.Blazor`, `Syncfusion`, `DevExpress`, `Telerik`, etc.) and has no `.antigravity-sdlc.json`:
- Reuse the repo's existing library dropdown/combobox component rather than building a custom debounced `<select>` from scratch.
- Do **not** auto-create `.antigravity-sdlc.json` silently; emit a 1-line tip suggesting `.antigravity-sdlc.json` (`{"preset": "third-party-relaxed"}`) or an `AGENTS.md` marker if permanent opt-out is desired.

## 4. UX States, Dark Mode & DOM Safety
- **UX States:** Handle **loading**, **empty**, and **error/validation** states; prevent double-submit during async actions.
- **Accessibility & Contrast:** Add `aria-label` on icon-only buttons, visible focus rings, form labels, and compliant Light/Dark Mode contrast.
- **Safe DOM Rendering:** Render dynamic text via `textContent` or framework-escaped bindings; zero raw dynamic `innerHTML` (and in WebForms use `<%: ... %>`/`HtmlEncode`, never raw `<%= %>`).

## 5. AV/EDR-Safe Mock Data (Prototypes & Inline Scripts)
- **No AV/EDR-Hostile Literals in Inline `<script>` (`[CRITICAL]` in QA):** In `_prototypes/*.html` (and any prototype/demo inline `<script>` blocks), **FORBIDDEN** to embed raw destructive CLI commands, encoded shell execution flags, download-and-execute shell pipes, filesystem path-traversal sequences targeting secret/config files, or dynamic script-execution/ActiveX loader primitives. Such literals trigger endpoint AV/EDR On-Access quarantine on both HTML prototypes and AI `.jsonl` session transcripts.
- **Sanitized Neutral Placeholders Only:** For security-guardrail demos, audit logs, or terminal simulators, always use descriptive neutral placeholders (e.g., `db-cli-client --action schema-drop`, `[outside-root]/env-secrets`, `git push [force-overwrite] origin main`) instead of live shell or exploit strings.

## 6. Visual Anti-Slop Rules
- **Intentional Hierarchy Over Generic AI Templates:** Avoid unrequested neon purple/cyan hero gradients, decorative pulsing badges, or generic 3-card filler grids that ignore the repo's existing palette and spacing tokens.
- **No Dead Controls or Fake Copy:** Every visible button, tab, link, and form control MUST be wired to real behavior or clearly marked disabled; never ship `href="#"`, `href="javascript:void(0)"`, empty Markdown links `[text]()`, or placeholder `Lorem ipsum` copy.
- **Real Interactive States:** Provide crisp, compact loading, empty, and error states matching the app's design system without cluttering the viewport.
