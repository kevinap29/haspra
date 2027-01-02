import { EXTERNAL_LINKS } from './constants';
import type { Lang } from './i18n';

export type ChangelogCategory = 'security' | 'fixed' | 'added' | 'changed';
export type ChangelogFilter = 'all' | ChangelogCategory;
export type ReleaseBadge = 'latest' | 'security' | 'public';

export interface InlineTextPart {
	text: string;
	isCode: boolean;
}

export interface ChangelogItem {
	lead: Record<Lang, string>;
	text: Record<Lang, string>;
	subItems?: Record<Lang, string>[];
}

export interface ChangelogGroup {
	category: ChangelogCategory;
	items: ChangelogItem[];
}

export interface ChangelogRelease {
	id: string;
	version: string;
	date: string;
	tests: string;
	badges: ReleaseBadge[];
	releaseUrl: string;
	compareUrl: string | null;
	compareLabel?: string;
	shaUrl: string;
	hasUpgradeBlock: boolean;
	summary: Record<Lang, string>;
	groups: ChangelogGroup[];
}

export const CHANGELOG_CATEGORY_STYLES: Record<
	ChangelogCategory,
	{ pillClass: string; dotColor: string }
> = {
	security: { pillClass: 'pill-rose', dotColor: 'var(--rose-400)' },
	fixed: { pillClass: 'pill-emerald', dotColor: 'var(--emerald-400)' },
	added: { pillClass: 'pill-teal', dotColor: 'var(--teal-400)' },
	changed: { pillClass: 'pill-sky', dotColor: 'var(--sky-400)' }
};

export const CHANGELOG_RELEASES: ChangelogRelease[] = [
	{
		id: 'v1.1.6',
		version: 'v1.1.6',
		date: '2027-01-02',
		tests: '706/706',
		badges: ['latest'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.1.6`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.1.5...v1.1.6`,
		compareLabel: 'v1.1.5...v1.1.6',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.1.6/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Dual-Mode Built-In SDLC Pack, Memory/Changelog Gates, Admin UI Copy & Bilingual Docs Sync',
			id: 'SDLC Pack Bawaan Dual-Mode, Gerbang Memory/Changelog, Copy Admin UI & Sinkronisasi Docs Bilingual'
		},
		groups: [
			{
				category: 'added',
				items: [
					{
						lead: {
							en: 'Memory Resolution & Phase 5 Changelog Gates (`assets/sdlc-pack/`, `docs/skills/haspra-workspace-lead.md`, `AGENTS.md`):',
							id: 'Gerbang Resolusi Memory & Changelog Fase 5 (`assets/sdlc-pack/`, `docs/skills/haspra-workspace-lead.md`, `AGENTS.md`):'
						},
						text: {
							en: 'Added canonical `repo_name` resolution (`AGENTS.md` first), `min_score: 0.60` / `memory_list` anti-miss rule, and a proactive Phase 5 `CHANGELOG.md` / versioning gate (including `pack.manifest.json` `packVersion`) across `assets/sdlc-pack/`, `docs/skills/haspra-workspace-lead.md`, and `AGENTS.md`.',
							id: 'Menambahkan resolusi kanonikal `repo_name` (prioritas `AGENTS.md`), aturan anti-miss `min_score: 0.60` / `memory_list`, serta gerbang proaktif Fase 5 `CHANGELOG.md` / versioning (termasuk `packVersion` pada `pack.manifest.json`) di `assets/sdlc-pack/`, `docs/skills/haspra-workspace-lead.md`, dan `AGENTS.md`.'
						}
					},
					{
						lead: {
							en: 'Built-In SDLC Pack & Dual-Mode Regression Tests (`EmbeddedSdlcPackAndGuardrailTests.cs`):',
							id: 'Tes Regresi Built-In SDLC Pack & Dual-Mode (`EmbeddedSdlcPackAndGuardrailTests.cs`):'
						},
						text: {
							en: 'Added P1–P7 & dual-mode regression coverage for the embedded SDLC pack and guardrails (`706/706` Release tests passing).',
							id: 'Menambahkan cakupan tes regresi P1–P7 & dual-mode untuk SDLC pack tertanam dan guardrail (`706/706` tes Release lolos).'
						}
					}
				]
			},
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Dual-Mode Built-In SDLC Pack Cleanup (`assets/sdlc-pack/`):',
							id: 'Pembersihan Built-In SDLC Pack Dual-Mode (`assets/sdlc-pack/`):'
						},
						text: {
							en: 'Cleaned up `qa-auditor.md`, `ui-prototyper.md`, `team-lead.md` (`### Memory MCP Sync`), `TEAM_LEAD_OPTIONAL_GATES.md`, `ENGINEERING_RULES.md` (`production` branch), `frontend-mobile-patterns/SKILL.md` (Microsoft Learn Docs MCP parity), and 9 plugin-path files (`haspra-sdlc` + `load_sdlc_context`, keeping `agy-fast`/`rtk` optional).',
							id: 'Membersihkan `qa-auditor.md`, `ui-prototyper.md`, `team-lead.md` (`### Memory MCP Sync`), `TEAM_LEAD_OPTIONAL_GATES.md`, `ENGINEERING_RULES.md` (branch `production`), `frontend-mobile-patterns/SKILL.md` (paritas Microsoft Learn Docs MCP), serta 9 file path plugin (`haspra-sdlc` + `load_sdlc_context`, menjaga `agy-fast`/`rtk` tetap opsional).'
						}
					},
					{
						lead: {
							en: 'Admin UI Copy, Website Docs & Demo Sync (`admin-ui/`, `website/`, `docs/`, `README*.md`):',
							id: 'Sinkronisasi Copy Admin UI, Docs Website & Demo (`admin-ui/`, `website/`, `docs/`, `README*.md`):'
						},
						text: {
							en: 'Updated Admin UI (`ApprovalQueue.svelte`, `App.svelte`, `SdlcBundleModal.svelte` — zero DTO changes), `website/` EN/ID Gate 2 cards, `cli-troubleshooting.md` `config.json` example, `admin-dashboard.md` keywords, removed unused `EXTERNAL_LINKS.companionAgents`, flipped `demo.html` to `BuiltIn`/`v1.1.6`, added the archival banner in `docs/Haspra Prototype Documentation.md`, and synced `README*.md`, `docs/Haspra Specification.md`, and `docs/{en,id}/installation-and-usage.md`.',
							id: 'Memperbarui Admin UI (`ApprovalQueue.svelte`, `App.svelte`, `SdlcBundleModal.svelte` — tanpa perubahan DTO), kartu Gate 2 EN/ID `website/`, contoh `config.json` `cli-troubleshooting.md`, kata kunci `admin-dashboard.md`, menghapus `EXTERNAL_LINKS.companionAgents` yang tidak terpakai, mengubah `demo.html` ke `BuiltIn`/`v1.1.6`, menambahkan banner arsip di `docs/Haspra Prototype Documentation.md`, serta menyelaraskan `README*.md`, `docs/Haspra Specification.md`, dan `docs/{en,id}/installation-and-usage.md`.'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.1.5',
		version: 'v1.1.5',
		date: '2027-01-01',
		tests: '705/705',
		badges: ['security'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.1.5`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.1.4...v1.1.5`,
		compareLabel: 'v1.1.4...v1.1.5',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.1.5/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Clean-Room Pre-Disk Anti-Slop Gate, Muara 6-MCP Ecosystem Sync, Token Redaction Parity & Glama TDQS Tool Polish',
			id: 'Gerbang Anti-Slop Pra-Disk Clean-Room, Sinkronisasi Ekosistem 6-MCP Muara, Paritas Redaksi Token & Poles TDQS Glama'
		},
		groups: [
			{
				category: 'added',
				items: [
					{
						lead: {
							en: 'Clean-Room Pre-Disk Anti-Slop Gate (`DiffAntiSlopScanner`, `AtomicEditEngine`, `ApplyEditsSlice`, `ApprovalQueue.svelte`):',
							id: 'Gerbang Anti-Slop Pra-Disk Clean-Room (`DiffAntiSlopScanner`, `AtomicEditEngine`, `ApplyEditsSlice`, `ApprovalQueue.svelte`):'
						},
						text: {
							en: 'Separated strict Objective Defect (`ERROR`: chat leftovers, truncation placeholder comments, broken empty links) from Advisory (`WARNING`: `unsafe-ts-cast`, debug statements, empty catch) rules with `CultureInvariant` ReDoS guards. Objective defects detected during `AtomicEditEngine.PrepareAsync` downgrade `Auto-Approve (Safe)` and skip `SessionRule` to manual Gate 4 approval with safe text-interpolated badges in `:5101`, plus Visual Anti-Slop rules in `UI_STANDARDS.md` & `qa-auditor.md`.',
							id: 'Memisahkan aturan Cacat Objektif (`ERROR`: sisa chat LLM, komentar placeholder pemotongan, tautan kosong rusak) dari Peringatan (`WARNING`: `unsafe-ts-cast`, debug, catch kosong) dengan proteksi ReDoS `CultureInvariant`. Cacat `ERROR` yang terdeteksi saat `AtomicEditEngine.PrepareAsync` menurunkan `Auto-Approve (Safe)` dan melewati `SessionRule` ke persetujuan manual Gate 4 dengan badge aman di `:5101`, plus aturan Visual Anti-Slop di `UI_STANDARDS.md` & `qa-auditor.md`.'
						}
					},
					{
						lead: {
							en: 'Version Manifest Parity Guard (`TelemetryAndSchemaV2Tests.cs`):',
							id: 'Tes Guard Paritas Manifest Versi (`TelemetryAndSchemaV2Tests.cs`):'
						},
						text: {
							en: 'Added an automated xUnit guard keeping `Directory.Build.props`, `HaspraVersion.FallbackVersion`, `server.json`, `admin-ui/package.json`, `website/package.json`, and `assets/sdlc-pack/pack.manifest.json` locked in sync (`705/705` tests passing).',
							id: 'Menambahkan tes xUnit otomatis yang mengunci keselarasan versi pada `Directory.Build.props`, `HaspraVersion.FallbackVersion`, `server.json`, `admin-ui/package.json`, `website/package.json`, dan `assets/sdlc-pack/pack.manifest.json` (`705/705` tes lolos).'
						}
					}
				]
			},
			{
				category: 'security',
				items: [
					{
						lead: {
							en: 'Muara Gateway Token (`mur_*`) Redaction Parity (`OutputRedactor.cs`):',
							id: 'Paritas Redaksi Token Muara Gateway (`mur_*`) (`OutputRedactor.cs`):'
						},
						text: {
							en: 'Added `MuaraTokenRegex()` scrubbing all 7 Muara token prefixes (`mur_{live,at,rt,sec,code,sess,poll}_*`) alongside `haspra_*` and `vlt_*` across tool outputs, diffs, and logs.',
							id: 'Menambahkan `MuaraTokenRegex()` yang meredaksi seluruh 7 prefix token Muara (`mur_{live,at,rt,sec,code,sess,poll}_*`) bersama `haspra_*` dan `vlt_*` di seluruh output tool, diff, dan log.'
						}
					}
				]
			},
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Muara Gateway & 6-Upstream MCP Ecosystem Sync (`assets/sdlc-pack/`, `haspra-workspace-lead.md`, `mcp-clients.md`):',
							id: 'Sinkronisasi Ekosistem Muara Gateway & 6 Upstream MCP (`assets/sdlc-pack/`, `haspra-workspace-lead.md`, `mcp-clients.md`):'
						},
						text: {
							en: 'Upgraded Built-In SDLC Pack triggers to capability/gateway-aware detection (preventing false Silent Skip behind `@Muara`), added Microsoft Learn Docs, GitHub Read-Only, and Svelte MCP guidance, fixed the legacy path in `webforms-legacy.md`, and documented Muara `CallTimeoutSec` (>= 180s) & `AllowedHosts` (`host.docker.internal`).',
							id: 'Memperbarui pemicu Built-In SDLC Pack ke deteksi berbasis kapabilitas/gateway (mencegah salah Silent Skip di balik `@Muara`), menambahkan panduan Microsoft Learn Docs, GitHub Read-Only, dan Svelte MCP, memperbaiki path lama di `webforms-legacy.md`, serta mendokumentasikan `CallTimeoutSec` Muara (>= 180 detik) & `AllowedHosts` (`host.docker.internal`).'
						}
					},
					{
						lead: {
							en: 'Glama TDQS Tool Routing Polish & Windows CI Anti-Flake (`HaspraMcpTools.cs`, `CliDxAndUpdateTests.cs`):',
							id: 'Poles Routing Tool Glama TDQS & Anti-Flake CI Windows (`HaspraMcpTools.cs`, `CliDxAndUpdateTests.cs`):'
						},
						text: {
							en: 'Refined all 8 MCP tool descriptions with sibling-tool routing guidance, fixed the stale `run_checks` return-field text, and raised the Windows PowerShell parity test timeout from `20s` to `60s` with full process-tree cleanup.',
							id: 'Memperjelas seluruh 8 deskripsi tool MCP dengan panduan pemilihan antar-tool, memperbaiki teks return-field `run_checks` yang basi, serta menaikkan timeout tes paritas PowerShell Windows dari `20s` ke `60s` dengan pembersihan pohon proses penuh.'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.1.4',
		version: 'v1.1.4',
		date: '2026-12-28',
		tests: '700/700',
		badges: [],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.1.4`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.1.3...v1.1.4`,
		compareLabel: 'v1.1.3...v1.1.4',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.1.4/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Net Token-Savings Accuracy, Head+Tail run_checks Truncation, Hardened Docker OCI (UID 10001 + Git + Smoke CI) & Exact-SHA Workflows',
			id: 'Akurasi Net Token Savings, Truncation Head+Tail run_checks, Hardening Docker OCI (UID 10001 + Git + Smoke CI) & Workflow Exact-SHA'
		},
		groups: [
			{
				category: 'added',
				items: [
					{
						lead: {
							en: 'Head+Tail Inline Truncation for `run_checks` (`SpillCacheStore`, `ControlledProcessRunner`, `NativeVerifyGateRunner`):',
							id: 'Truncation Inline Head+Tail untuk `run_checks` (`SpillCacheStore`, `ControlledProcessRunner`, `NativeVerifyGateRunner`):'
						},
						text: {
							en: 'Added `Rune`-boundary-safe, newline-aligned `TruncateHeadTailUtf8Safe` (`tailRatio = 0.65`) for `stdout` inline budgeting so final test summaries (`Passed/Failed/Total`) remain visible inline while preserving `stderr` reservation and full `spillId` pagination.',
							id: 'Menambahkan `TruncateHeadTailUtf8Safe` yang aman batas `Rune` & selaras baris baru (`tailRatio = 0.65`) untuk anggaran inline `stdout`, menjaga ringkasan hasil tes (`Passed/Failed/Total`) tetap terlihat tanpa memutus reservasi `stderr` maupun paginasi `spillId`.'
						}
					},
					{
						lead: {
							en: 'Automated Docker OCI Smoke CI (`scripts/docker-smoke.sh`, `.github/workflows/docker-smoke.yml`, `release.yml`):',
							id: 'CI Smoke Test Docker OCI Otomatis (`scripts/docker-smoke.sh`, `.github/workflows/docker-smoke.yml`, `release.yml`):'
						},
						text: {
							en: 'Added automated container build & recreate persistence checks verifying non-root UID/GID `10001:10001`, minimal `git`, persistent named-volume `config.json` / `haspra.db` (`0600`), and live `--stdio` MCP `list_workspaces` + `git_status_diff`, gating `publish-docker` before pushing to GHCR.',
							id: 'Menambahkan pengujian otomatis build & persistensi lintas recreate container untuk memverifikasi non-root UID/GID `10001:10001`, `git` minimal, persistensi named volume `config.json` / `haspra.db` (`0600`), serta MCP `--stdio` `list_workspaces` + `git_status_diff`, sekaligus menjadi gerbang `publish-docker` sebelum push ke GHCR.'
						}
					}
				]
			},
			{
				category: 'fixed',
				items: [
					{
						lead: {
							en: 'Net Token-Savings Telemetry & Anti-Double-Counting (`ReadSlicesSlice`, `AuditSlices`, Admin UI `:5101`):',
							id: 'Telemetri Net Token Savings & Anti-Double-Counting (`ReadSlicesSlice`, `AuditSlices`, Admin UI `:5101`):'
						},
						text: {
							en: 'Tagged `read_slices(spillId)` pagination audits with `isSpillRead: true` (zero SQLite schema changes) and updated backend aggregation + live SSE updates in `TokenSavingsCard.svelte` to deduct spill read-back bytes from gross withheld savings without inflating `SpillCount` or `TotalRawBytes`.',
							id: 'Menandai audit paginasi `read_slices(spillId)` dengan `isSpillRead: true` (tanpa ubah skema SQLite) serta menyelaraskan agregator backend + pembaruan SSE live di `TokenSavingsCard.svelte` agar byte baca-ulang spill dikurangi dari penghematan gross tanpa menggembungkan `SpillCount` maupun `TotalRawBytes`.'
						}
					},
					{
						lead: {
							en: 'Exact-SHA Checkout Across All SHA-256 GitHub Actions Workflows & `GitContextService` Resilience:',
							id: 'Checkout Exact-SHA di Seluruh Workflow GitHub Actions SHA-256 & Ketahanan `GitContextService`:'
						},
						text: {
							en: 'Updated `ci.yml`, `codeql.yml`, `pages.yml`, `release.yml`, and `docker-smoke.yml` to fetch `$EXPECTED_SHA` directly (preventing false SHA-mismatch failures on rapid merges to `main`), pinned `deploy/glama.Dockerfile` to UID/GID `10001:10001` with minimal `git` + `safe.directory`, and guarded `GitContextService` against missing host `git` binaries.',
							id: 'Memperbarui `ci.yml`, `codeql.yml`, `pages.yml`, `release.yml`, dan `docker-smoke.yml` agar menarik `$EXPECTED_SHA` langsung (mencegah kegagalan SHA-mismatch palsu saat merge cepat ke `main`), mengunci `deploy/glama.Dockerfile` ke UID/GID `10001:10001` dengan `git` minimal + `safe.directory`, serta melindungi `GitContextService` saat binary `git` tidak ada di host.'
						}
					}
				]
			},
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'SvelteKit 3 Navigation Guard, Docker Docs Parity & Dependency Updates:',
							id: 'Guard Navigasi SvelteKit 3, Paritas Dokumen Docker & Pembaruan Dependensi:'
						},
						text: {
							en: 'Updated `docs/skills/haspra-workspace-lead.md` and embedded `assets/sdlc-pack/` to confirm config filenames via glob before `quick_outline` and recognize SvelteKit 3 `vite.config.*`, synced named-volume Docker snippets + `chown 10001:10001` bind-mount notes across EN/ID docs, and bundled NuGet (`Microsoft.NET.Test.Sdk` `17.14.2` CVE-2026-105544, `FluentValidation` `11.12.0`) & GitHub Actions updates (`700/700` tests passing).',
							id: 'Memperbarui `docs/skills/haspra-workspace-lead.md` dan `assets/sdlc-pack/` tertanam agar memastikan file konfigurasi via glob sebelum `quick_outline` serta mengenali `vite.config.*` SvelteKit 3, menyelaraskan perintah Docker named volume + catatan bind-mount `chown 10001:10001` di seluruh dokumen EN/ID, serta menyertakan pembaruan NuGet (`Microsoft.NET.Test.Sdk` `17.14.2` CVE-2026-105544, `FluentValidation` `11.12.0`) & GitHub Actions (`700/700` tes lolos).'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.1.3',
		version: 'v1.1.3',
		date: '2026-12-27',
		tests: '697/697',
		badges: ['security'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.1.3`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.1.2...v1.1.3`,
		compareLabel: 'v1.1.2...v1.1.3',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.1.3/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'TDQS JSON Schema 2020-12 & Typed outputSchema, Official MCP Registry + GHCR OCI, Vaultra Companion Redaction & Two-Way Ecosystem Sync',
			id: 'TDQS JSON Schema 2020-12 & Typed outputSchema, Official MCP Registry + GHCR OCI, Redaksi Token Vaultra & Sinkronisasi Ekosistem Dua Arah'
		},
		groups: [
			{
				category: 'added',
				items: [
					{
						lead: {
							en: 'TDQS JSON Schema 2020-12 & Typed `outputSchema` (`HaspraMcpSchemaOptions`, `HaspraMcpTools`):',
							id: 'TDQS JSON Schema 2020-12 & Typed `outputSchema` (`HaspraMcpSchemaOptions`, `HaspraMcpTools`):'
						},
						text: {
							en: 'Added `HaspraMcpSchemaOptions` and shared `AddHaspraMcpTools()` registration across both Streamable HTTP `/mcp` and `--stdio` transports, translating `.NET DataAnnotations` (`[Range]`, `[MinLength]`, `[MaxLength]`, `[AllowedValues]`) into formal JSON Schema 2020-12 keywords and advertising typed `outputSchema` + dual `TextContentBlock` & `StructuredContent` across all 8 MCP tools with zero breaking changes.',
							id: 'Menambahkan `HaspraMcpSchemaOptions` dan registrasi DRY `AddHaspraMcpTools()` di transport Streamable HTTP `/mcp` maupun `--stdio`, menerjemahkan `.NET DataAnnotations` (`[Range]`, `[MinLength]`, `[MaxLength]`, `[AllowedValues]`) ke keyword JSON Schema 2020-12 formal serta memancarkan `outputSchema` bertipe + dual `TextContentBlock` & `StructuredContent` di seluruh 8 tool MCP tanpa breaking change.'
						}
					},
					{
						lead: {
							en: 'Official MCP Registry (`server.json`) & GHCR OCI Release Job:',
							id: 'Official MCP Registry (`server.json`) & Job Rilis GHCR OCI:'
						},
						text: {
							en: 'Added root `server.json` (`2025-12-11/server.schema.json`, `io.github.kevinap29/haspra`), OCI ownership label + `/p:EnableSourceControlManagerQueries=false` in `deploy/glama.Dockerfile`, and a SHA-256-compatible `publish-docker` job in `.github/workflows/release.yml` publishing `ghcr.io/kevinap29/haspra`.',
							id: 'Menambahkan root `server.json` (`2025-12-11/server.schema.json`, `io.github.kevinap29/haspra`), label kepemilikan OCI + `/p:EnableSourceControlManagerQueries=false` pada `deploy/glama.Dockerfile`, serta job `publish-docker` kompatibel Git SHA-256 di `.github/workflows/release.yml` untuk menerbitkan `ghcr.io/kevinap29/haspra`.'
						}
					}
				]
			},
			{
				category: 'security',
				items: [
					{
						lead: {
							en: 'Companion Vaultra Token Redaction & Tightened OAuth Consent CSP:',
							id: 'Redaksi Token Pendamping Vaultra & Penguatan CSP Consent OAuth:'
						},
						text: {
							en: 'Extended `OutputRedactor` to scrub all 7 Vaultra MCP token prefixes (`vlt_live_*`, `vlt_at_*`, `vlt_rt_*`, `vlt_sec_*`, `vlt_code_*`, `vlt_sess_*`, `vlt_poll_*`) alongside `haspra_*`, and tightened `GET /oauth/authorize` CSP with `base-uri \'self\'; form-action \'self\'`.',
							id: 'Memperluas `OutputRedactor` agar meredaksi seluruh 7 prefix token Vaultra MCP (`vlt_live_*`, `vlt_at_*`, `vlt_rt_*`, `vlt_sec_*`, `vlt_code_*`, `vlt_sess_*`, `vlt_poll_*`) bersama `haspra_*`, serta memperketat CSP `GET /oauth/authorize` dengan `base-uri \'self\'; form-action \'self\'`.'
						}
					}
				]
			},
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Two-Way Vaultra Sync & Full Landing/Docs Alignment (Docker, --stdio, Built-In Pack & Telemetry):',
							id: 'Sinkronisasi Vaultra Dua Arah & Penyelarasan Penuh Landing/Docs (Docker, --stdio, Built-In Pack & Telemetri):'
						},
						text: {
							en: 'Updated embedded `team-lead` / `TEAM_LEAD_OPTIONAL_GATES` to accept `vaultra` or `vaultra_memory`, added Silent-Skip companion memory guidance to `docs/skills/haspra-workspace-lead.md`, upgraded the landing page Hero & QuickStart with 4 install/run tabs (`Windows`, `Linux / macOS`, `Docker GHCR`, `Local --stdio`), aligned all EN/ID docs (`quick-start`, `installation-update`, `mcp-tools`, `architecture-security`, `admin-dashboard`, `mcp-clients`), `README*.md`, and `AGENTS.md` with v1.1.3 source code, and cross-linked Vaultra MCP in the footer (`697/697` tests passing).',
							id: 'Memperbarui `team-lead` / `TEAM_LEAD_OPTIONAL_GATES` agar menerima `vaultra` maupun `vaultra_memory`, menambahkan panduan Memory MCP (Silent Skip) ke `docs/skills/haspra-workspace-lead.md`, meningkatkan Hero & QuickStart landing page dengan 4 tab instalasi (`Windows`, `Linux / macOS`, `Docker GHCR`, `Local --stdio`), menyelaraskan seluruh docs EN/ID (`quick-start`, `installation-update`, `mcp-tools`, `architecture-security`, `admin-dashboard`, `mcp-clients`), `README*.md`, dan `AGENTS.md` terhadap source code v1.1.3, serta menautkan Vaultra MCP di footer (`697/697` tes lolos).'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.1.2',
		version: 'v1.1.2',
		date: '2026-12-27',
		tests: '696/696',
		badges: [],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.1.2`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.1.1...v1.1.2`,
		compareLabel: 'v1.1.1...v1.1.2',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.1.2/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Clean CLI `doctor --json` Stdout, Built-In SDLC Pack Vaultra/haspra-sdlc Parity, Canonical Apache-2.0 License, OSS Community Health 100% & Svelte 5 Dialog Cleanup',
			id: 'Stdout CLI `doctor --json` Bersih, Paritas Vaultra/haspra-sdlc di SDLC Pack, Lisensi Canonical Apache-2.0, Community Health 100% & Cleanup Dialog Svelte 5'
		},
		groups: [
			{
				category: 'fixed',
				items: [
					{
						lead: {
							en: 'Pure `haspra doctor --json` Stdout & EF Core Log Filtering (`HaspraHostEntryPoint`):',
							id: 'Stdout Murni `haspra doctor --json` & Filter Log EF Core (`HaspraHostEntryPoint`):'
						},
						text: {
							en: 'Cleared default console logging providers for CLI invocations (`doctor`, `setup`, `init`, `check-config`, `token`), raised `DbLoggerCategory.Database.Command` to `LogLevel.Warning` in daemon mode, switched host disposal to `await using var app`, and added an end-to-end `HaspraHostEntryPoint.RunAsync(["doctor", "--json"])` regression test so JSON parsers (`ConvertFrom-Json`, `jq`) never receive EF Core `info:` output on stdout.',
							id: 'Membersihkan console logger bawaan untuk pemanggilan CLI (`doctor`, `setup`, `init`, `check-config`, `token`), menaikkan `DbLoggerCategory.Database.Command` ke `LogLevel.Warning` pada mode daemon, mengubah disposal host menjadi `await using var app`, serta menambahkan regression test E2E `HaspraHostEntryPoint.RunAsync(["doctor", "--json"])` agar parser JSON (`ConvertFrom-Json`, `jq`) tidak pernah tercemar log `info:` EF Core di stdout.'
						}
					},
					{
						lead: {
							en: 'Canonical `Apache-2.0` License Detection & Svelte 5 `{@attach}` Dialog Cleanup:',
							id: 'Deteksi Lisensi Canonical `Apache-2.0` & Cleanup Dialog `{@attach}` Svelte 5:'
						},
						text: {
							en: 'Replaced `LICENSE` with verbatim canonical Apache-2.0 text (moving attribution to `NOTICE`) to resolve GitHub `NOASSERTION` license detection, and migrated `SupportModal.svelte` and `SearchModal.svelte` to Svelte 5 `{@attach}` attachments with deterministic unmount cleanup.',
							id: 'Mengganti `LICENSE` dengan teks canonical verbatim Apache-2.0 (memindahkan atribusi ke `NOTICE`) untuk memperbaiki deteksi lisensi `NOASSERTION` GitHub, serta memigrasikan `SupportModal.svelte` dan `SearchModal.svelte` ke Svelte 5 `{@attach}` dengan cleanup unmount deterministik.'
						}
					}
				]
			},
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Built-In SDLC Pack Ready for Full `vaultra` + `haspra-sdlc` Migration:',
							id: 'Built-In SDLC Pack Siap Migrasi Penuh `vaultra` + `haspra-sdlc`:'
						},
						text: {
							en: 'Updated embedded SDLC agents/rules (`team-lead`, `TEAM_LEAD_OPTIONAL_GATES`, `qa-auditor`, `frontend-mobile`, `devops-release`, `fullstack-engineer`, `RATIO_PROFILES`, `frontend-mobile-patterns`) to auto-detect either `vaultra` or `central_memory` MCP (preferring `vaultra` with two-step `memory_forget`), point to `~/.gemini/config/plugins/haspra-sdlc/` with legacy fallback, and support native stack build/test verification without requiring external `verify-gate.mjs`.',
							id: 'Memperbarui agen/aturan SDLC bawaan (`team-lead`, `TEAM_LEAD_OPTIONAL_GATES`, `qa-auditor`, `frontend-mobile`, `devops-release`, `fullstack-engineer`, `RATIO_PROFILES`, `frontend-mobile-patterns`) agar otomatis mendeteksi MCP `vaultra` atau `central_memory` (prioritas `vaultra` dengan `memory_forget` 2-tahap), mengarah ke `~/.gemini/config/plugins/haspra-sdlc/` dengan fallback lama, dan mendukung verifikasi build/test native tanpa wajib `verify-gate.mjs` eksternal.'
						}
					},
					{
						lead: {
							en: 'OSS Community Health 100%, Glama.ai Parity & GitHub Sponsors:',
							id: 'OSS Community Health 100%, Paritas Glama.ai & GitHub Sponsors:'
						},
						text: {
							en: 'Added `.dockerignore`, `NOTICE`, `CODE_OF_CONDUCT.md`, `CONTRIBUTING.md`, `SECURITY.md`, GitHub Issue/PR templates, `.github/dependabot.yml`, static `favicon.svg` and `logo-400.png`, Glama.ai score badge & backlink in `README.md`/`README.id.md`, and wired GitHub Sponsors across `.github/FUNDING.yml`, READMEs, and the docs website (`696/696` tests passing).',
							id: 'Menambahkan `.dockerignore`, `NOTICE`, `CODE_OF_CONDUCT.md`, `CONTRIBUTING.md`, `SECURITY.md`, template Issue/PR GitHub, `.github/dependabot.yml`, aset statis `favicon.svg` dan `logo-400.png`, badge skor & backlink Glama.ai di `README.md`/`README.id.md`, serta mengintegrasikan GitHub Sponsors di `.github/FUNDING.yml`, README, dan situs dokumentasi (`696/696` tes lolos).'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.1.1',
		version: 'v1.1.1',
		date: '2026-12-27',
		tests: '694/694',
		badges: ['security'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.1.1`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.1.0...v1.1.1`,
		compareLabel: 'v1.1.0...v1.1.1',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.1.1/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Gate 3 Supervision Hardening (AlwaysAsk Lock, SessionRule & Full TTL) + Linux/macOS Single-File Restart Fix',
			id: 'Penguatan Supervisi Gate 3 (Kunci AlwaysAsk, TTL SessionRule & Mode Full) + Fix Restart Single-File Unix'
		},
		groups: [
			{
				category: 'security',
				items: [
					{
						lead: {
							en: '`AlwaysAsk` Absolute Lock & Immediate SessionRule Purge:',
							id: 'Kunci Mutlak `AlwaysAsk` & Pembersihan Instan SessionRule:'
						},
						text: {
							en: 'Workspaces set to `AlwaysAsk` now bypass pre-existing Session Rules across `apply_edits` and `run_checks`, omit Approve-for-Session options at Gate 4, and immediately purge existing workspace rules when toggled to `AlwaysAsk` or `ReadOnly`.',
							id: 'Workspace dengan mode `AlwaysAsk` kini mengabaikan Session Rules pada `apply_edits` maupun `run_checks`, meniadakan opsi Approve-for-Session di Gate 4, serta langsung menghapus aturan sesi saat workspace diubah ke `AlwaysAsk` atau `ReadOnly`.'
						}
					},
					{
						lead: {
							en: '`run_checks` SessionRule Safe-Allowlist Parity:',
							id: 'Paritas Safe-Allowlist SessionRule pada `run_checks`:'
						},
						text: {
							en: '`TryMatchRunChecks` re-verifies `IsSafeRunChecksCommand` on every match and restricts session scopes to Safe commands only—preventing bypasses via `dotnet format` without `--verify-no-changes`, `npm -w/--workspace`, MSBuild overrides, or freeform `node`/`python` rules.',
							id: '`TryMatchRunChecks` memverifikasi ulang `IsSafeRunChecksCommand` pada setiap pencocokan dan membatasi opsi sesi hanya untuk perintah Safe—menutup celah `dotnet format` tanpa `--verify-no-changes`, `npm -w/--workspace`, override MSBuild, maupun aturan `node`/`python` bebas.'
						}
					},
					{
						lead: {
							en: 'TTL-Bounded Session Rules, Loop Breaker Auto-Clear & `Full` Mode Auto-OFF:',
							id: 'Session Rules Ber-TTL, Auto-Clear Loop Breaker & Auto-OFF Mode `Full`:'
						},
						text: {
							en: 'Added `SessionRuleTtlMinutes` (default `60m`), automatic Session Rule clearing when `LoopBreaker` trips, and `AutoApproveFullTtlMinutes` (default `30m`) that auto-downgrades Global `Full` mode back to `OFF` with SSE + SQLite audit events.',
							id: 'Menambahkan `SessionRuleTtlMinutes` (default `60m`), pembersihan otomatis Session Rules saat `LoopBreaker` trip, serta `AutoApproveFullTtlMinutes` (default `30m`) yang otomatis menurunkan mode Global `Full` kembali ke `OFF` dengan event SSE + audit SQLite.'
						}
					}
				]
			},
			{
				category: 'fixed',
				items: [
					{
						lead: {
							en: 'Linux/macOS Single-File `haspra update --restart` Assembly Preload:',
							id: 'Preload Assembly `haspra update --restart` Single-File Linux/macOS:'
						},
						text: {
							en: 'Eagerly preloads `System.Diagnostics.Process` and post-swap dependencies before `AtomicSwapBinaryAsync` on non-Windows single-file binaries and delegates Unix daemon restart to the freshly swapped binary.',
							id: 'Memuat lebih awal `System.Diagnostics.Process` beserta dependensi pasca-swap sebelum `AtomicSwapBinaryAsync` pada binary single-file non-Windows serta mendelegasikan restart daemon Unix ke binary baru.'
						}
					}
				]
			},
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Admin UI TTL Countdowns & Bilingual Supervision Docs:',
							id: 'Countdown TTL Admin UI & Dokumentasi Supervisi Dwibahasa:'
						},
						text: {
							en: 'Displayed live remaining TTL badges in `SessionRulesDrawer` and `Auto-OFF` countdown in `StatusBanners`, added Google Gemini Web MCP Supervision guidance in EN/ID docs, and synced all 11 version manifests (`694/694` tests passing).',
							id: 'Menampilkan lencana sisa TTL live di `SessionRulesDrawer` dan countdown `Auto-OFF` di `StatusBanners`, menambahkan panduan Supervisi MCP Google Gemini Web di dokumentasi EN/ID, serta menyinkronkan seluruh 11 manifest versi (`694/694` tes lolos).'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.1.0',
		version: 'v1.1.0',
		date: '2026-12-26',
		tests: '688/688',
		badges: [],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.1.0`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.0.9...v1.1.0`,
		compareLabel: 'v1.0.9...v1.1.0',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.1.0/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Built-In Embedded SDLC Pack, Native Verify Gate, Doctor/Clients Sync CLI, --stdio & Token Telemetry',
			id: 'Paket SDLC Tertanam, Verify Gate Native, CLI Doctor/Clients Sync, --stdio & Telemetri Token'
		},
		groups: [
			{
				category: 'added',
				items: [
					{
						lead: {
							en: 'Built-In Embedded SDLC Pack & Native C# Guardrails (Zero Node.js):',
							id: 'Paket SDLC Tertanam & Guardrail C# Native (Bebas Node.js):'
						},
						text: {
							en: 'Bundled 11 agents, 4 rules, and 5 skills inside the .NET 10 binary with native C# command guardrails (`haspra guardrail-check`) and Option 1A non-breaking upgrade.',
							id: 'Membundel 11 agent, 4 aturan, dan 5 skill di dalam binary .NET 10 lengkap dengan guardrail perintah C# native (`haspra guardrail-check`) dan upgrade non-breaking Opsi 1A.'
						}
					},
					{
						lead: {
							en: 'Native Multi-Stack `verify_gate` & Diff Anti-Slop Scanner:',
							id: '`verify_gate` Multi-Stack Native & Diff Anti-Slop Scanner:'
						},
						text: {
							en: 'Auto-detects .NET, Node/npm (Vitest-aware, respects `.gitignore`), and Python without Node.js, paired with a zero-dep diff-only hygiene scanner.',
							id: 'Mendeteksi otomatis .NET, Node/npm (sadar Vitest & `.gitignore`), dan Python tanpa Node.js, dipadukan dengan pemindai kebersihan diff tanpa dependensi.'
						}
					},
					{
						lead: {
							en: '`haspra doctor` & Opt-In 7-Target `haspra clients sync`:',
							id: '`haspra doctor` & `haspra clients sync` Opt-In 7 Target:'
						},
						text: {
							en: 'Cross-OS diagnostics (`--json`) and SHA-256 managed SDLC sync for Antigravity, Claude, Codex, Cursor, OpenCode, Copilot, and `agentskills.io` with strict `director-agent` non-collision guards.',
							id: 'Diagnostik lintas-OS (`--json`) dan sinkronisasi SDLC terkelola SHA-256 untuk Antigravity, Claude, Codex, Cursor, OpenCode, Copilot, dan `agentskills.io` dengan proteksi non-kolisi `director-agent`.'
						}
					},
					{
						lead: {
							en: 'Local `--stdio` Transport, Glama.ai Packaging & Token-Savings Telemetry:',
							id: 'Transport `--stdio`, Paket Glama.ai & Telemetri Penghematan Token:'
						},
						text: {
							en: 'Added `haspra --stdio`, MCP tool annotations, `glama.json` + `deploy/glama.Dockerfile`, SHA-256 CodeQL workflow, SQLite v2 `raw_bytes`/`returned_bytes` tracking, and live Token Savings card in Admin Console (`:5101`).',
							id: 'Menambahkan `haspra --stdio`, anotasi MCP tool, `glama.json` + `deploy/glama.Dockerfile`, workflow CodeQL SHA-256, pelacakan SQLite v2 `raw_bytes`/`returned_bytes`, dan kartu Token Savings live di Admin Console (`:5101`).'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.0.9',
		version: 'v1.0.9',
		date: '2026-12-25',
		tests: '632/632',
		badges: [],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.0.9`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.0.8...v1.0.9`,
		compareLabel: 'v1.0.8...v1.0.9',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.0.9/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Tailwind v4 Utility-First UI, Anti-Pileup UX & SvelteKit 3',
			id: 'UI Utility-First Tailwind v4, UX Anti-Pileup & Upgrade SvelteKit 3'
		},
		groups: [
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Utility-First Tailwind CSS v4 Refactor (`admin-ui/`, `website/`):',
							id: 'Refaktor Utility-First Tailwind CSS v4 (`admin-ui/`, `website/`):'
						},
						text: {
							en: 'Migrated both the embedded Admin Console (`:5101`) and documentation site to utility-first Tailwind v4 styling.',
							id: 'Memigrasikan Admin Console tertanam (`:5101`) dan situs dokumentasi ke styling utility-first Tailwind v4.'
						}
					},
					{
						lead: {
							en: 'Changelog & Anti-Pileup Navigation UX:',
							id: 'UX Changelog & Navigasi Anti-Pileup:'
						},
						text: {
							en: 'Moved changelog version tags into a sticky right sidebar on desktop with a searchable dropdown on mobile, and added anti-pileup caps plus keyboard navigation across pickers and chips.',
							id: 'Memindahkan tag versi changelog ke sidebar kanan sticky di desktop dengan dropdown pencarian di mobile, serta menambahkan batas anti-pileup dan navigasi keyboard di seluruh picker dan chip.'
						}
					},
					{
						lead: {
							en: 'SvelteKit 3 + Vite 8 Upgrade (`website/`):',
							id: 'Upgrade SvelteKit 3 + Vite 8 (`website/`):'
						},
						text: {
							en: 'Upgraded `website/` to SvelteKit 3, Vite 8, and `@sveltejs/adapter-static` v4 with `mdsvexModuleScriptFix()` for warning-free Svelte 5 builds (`0` audit vulnerabilities, `0` build warnings).',
							id: 'Meng-upgrade `website/` ke SvelteKit 3, Vite 8, dan `@sveltejs/adapter-static` v4 dengan `mdsvexModuleScriptFix()` untuk build Svelte 5 bebas peringatan (`0` kerentanan audit, `0` build warning).'
						}
					},
					{
						lead: {
							en: 'EN/ID Documentation Sync:',
							id: 'Sinkronisasi Dokumentasi EN/ID:'
						},
						text: {
							en: 'Updated and deduplicated bilingual documentation covering keyboard shortcuts, active process force-stop, Global Auto-Approve modes, High-Risk manifests, OS secret protection, 8.8 KB spill pagination, and troubleshooting.',
							id: 'Memperbarui dan mendeduplikasi dokumentasi dwibahasa yang mencakup pintasan keyboard, penghentian paksa proses aktif, mode Global Auto-Approve, manifest High-Risk, perlindungan secret OS, paginasi spill 8.8 KB, dan troubleshooting.'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.0.8',
		version: 'v1.0.8',
		date: '2026-12-25',
		tests: '632/632',
		badges: ['security'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.0.8`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.0.7...v1.0.8`,
		compareLabel: 'v1.0.7...v1.0.8',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.0.8/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Atomic Unix 0600 Secret Protection & Fail-Closed File Permissions',
			id: 'Perlindungan Secret Unix 0600 Atomik & Izin File Fail-Closed'
		},
		groups: [
			{
				category: 'security',
				items: [
					{
						lead: {
							en: 'Atomic `0600` creation mode & fail-closed permissions on Unix (`UnixFileModeSecretProtector`):',
							id: 'Mode pembuatan file `0600` atomik & izin fail-closed di Unix (`UnixFileModeSecretProtector`):'
						},
						text: {
							en: 'Replaced post-write `File.SetUnixFileMode` and empty `catch { }` blocks in `src/Haspra.Security/SecretProtectors.cs` with atomic `FileStreamOptions.UnixCreateMode = 0600` (guarded by `!OperatingSystem.IsWindows()`), `Directory.CreateDirectory(dir, 0700)`, and fail-closed `File.SetUnixFileMode` re-enforcement to eliminate the umask race window when writing `secrets.dat` on Linux and macOS.',
							id: 'Mengganti pemanggilan `File.SetUnixFileMode` pasca-tulis serta blok `catch { }` kosong di `src/Haspra.Security/SecretProtectors.cs` dengan `FileStreamOptions.UnixCreateMode = 0600` atomik (dilindungi `!OperatingSystem.IsWindows()`), `Directory.CreateDirectory(dir, 0700)`, dan penegakan ulang `File.SetUnixFileMode` fail-closed untuk menutup celah race window umask saat menulis `secrets.dat` di Linux dan macOS.'
						}
					}
				]
			},
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Expanded automated test suite & `v1.0.8` release metadata sync:',
							id: 'Perluasan suite tes otomatis & sinkronisasi metadata rilis `v1.0.8`:'
						},
						text: {
							en: 'Added regression test `UnixFileModeSecretProtector_WritesAtomically_AndEnforces0600OnUnix` in `tests/Haspra.Tests/AuthAndCliTests.cs` (expanding the automated suite to `632/632` passing tests) and synced `v1.0.8` version metadata (`HaspraVersion.FallbackVersion`, `admin-ui`, `website`, static demo) and the bilingual `/changelog` catalog.',
							id: 'Menambahkan tes regresi `UnixFileModeSecretProtector_WritesAtomically_AndEnforces0600OnUnix` pada `tests/Haspra.Tests/AuthAndCliTests.cs` (memperluas suite otomatis menjadi `632/632` tes lolos) serta menyinkronkan metadata versi `v1.0.8` (`HaspraVersion.FallbackVersion`, `admin-ui`, `website`, demo statis) dan katalog dwibahasa `/changelog`.'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.0.7',
		version: 'v1.0.7',
		date: '2026-12-24',
		tests: '631/631',
		badges: ['security'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.0.7`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.0.6...v1.0.7`,
		compareLabel: 'v1.0.6...v1.0.7',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.0.7/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Verify-Gate Custom Command Guard & High-Risk Manifest Hardening',
			id: 'Pengamanan Custom Command Verify-Gate & Hardening Manifest Berisiko Tinggi'
		},
		groups: [
			{
				category: 'security',
				items: [
					{
						lead: {
							en: 'Disable untrusted `customVerifyCommands` in `verify_gate` preset (`SdlcGuardrailBridge`):',
							id: 'Nonaktifkan `customVerifyCommands` tak tepercaya pada preset `verify_gate` (`SdlcGuardrailBridge`):'
						},
						text: {
							en: 'Automatically passes `--no-custom-commands` when invoking `scripts/verify-gate.mjs` via `run_checks(preset: "verify_gate")` and records `verify_gate:no_custom_commands` in `rulesChecked`, preventing target repositories from executing arbitrary commands defined in `.antigravity-sdlc.json` on remote MCP runs while staying backward-compatible with older `verify-gate.mjs` scripts.',
							id: 'Secara otomatis meneruskan `--no-custom-commands` saat menjalankan `scripts/verify-gate.mjs` melalui `run_checks(preset: "verify_gate")` serta mencatat `verify_gate:no_custom_commands` pada `rulesChecked`, mencegah repositori target mengeksekusi perintah bebas dari `.antigravity-sdlc.json` pada runner MCP remote sambil tetap kompatibel mundur dengan skrip `verify-gate.mjs` versi lama.'
						}
					},
					{
						lead: {
							en: 'Classify `.antigravity-sdlc.json` as a High-Risk manifest in Gate 3 (`Gate3PolicyEvaluator`):',
							id: 'Klasifikasi `.antigravity-sdlc.json` sebagai manifest High-Risk pada Gate 3 (`Gate3PolicyEvaluator`):'
						},
						text: {
							en: 'Added `.antigravity-sdlc.json` (case-insensitive) to `HighRiskManifestFileNames` so edits to per-repo guardrail configuration files are excluded from `Auto-Approve (Safe)` and `SessionRuleStore` fast-paths and always require explicit Gate 4 manual approval (`Approve Once`).',
							id: 'Menambahkan `.antigravity-sdlc.json` (case-insensitive) ke `HighRiskManifestFileNames` agar perubahan pada file konfigurasi guardrail per-repo dikecualikan dari jalur cepat `Auto-Approve (Safe)` maupun `SessionRuleStore` dan wajib melalui persetujuan manual Gate 4 (`Approve Once`).'
						}
					}
				]
			},
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Expanded automated test suite, specification & `v1.0.7` release metadata sync:',
							id: 'Perluasan suite tes otomatis, spesifikasi & sinkronisasi metadata rilis `v1.0.7`:'
						},
						text: {
							en: 'Added regression tests in `GuardrailAndProcessRunnerTests` and `Gate3And4ApprovalLoopBreakerTests` (expanding the automated suite to `631/631` passing tests), updated `docs/Haspra Specification.md`, and synced `v1.0.7` version metadata (`HaspraVersion.FallbackVersion`, `admin-ui`, `website`, static demo) and the bilingual `/changelog` catalog.',
							id: 'Menambahkan tes regresi pada `GuardrailAndProcessRunnerTests` dan `Gate3And4ApprovalLoopBreakerTests` (memperluas suite otomatis menjadi `631/631` tes lolos), memperbarui `docs/Haspra Specification.md`, serta menyinkronkan metadata versi `v1.0.7` (`HaspraVersion.FallbackVersion`, `admin-ui`, `website`, demo statis) dan katalog dwibahasa `/changelog`.'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.0.6',
		version: 'v1.0.6',
		date: '2026-12-22',
		tests: '629/629',
		badges: ['security'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.0.6`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.0.5...v1.0.6`,
		compareLabel: 'v1.0.5...v1.0.6',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.0.6/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Replace-Semantics Config Binder, Svelte 5 Admin UI Resilience & Default Alignment',
			id: 'Binder Konfigurasi Replace-Semantics, Ketahanan Admin UI Svelte 5 & Penyelarasan Default'
		},
		groups: [
			{
				category: 'security',
				items: [
					{
						lead: {
							en: 'Replace-semantics configuration binder (`HaspraOptionsBinder`, `HaspraHostEntryPoint`, `HaspraOptions`):',
							id: 'Binder konfigurasi dengan semantik replace (`HaspraOptionsBinder`, `HaspraHostEntryPoint`, `HaspraOptions`):'
						},
						text: {
							en: 'Introduced a dedicated two-pass configuration binder enforcing replace semantics on list options instead of .NET ConfigurationBinder list-append behavior:',
							id: 'Memperkenalkan binder konfigurasi dua-fase khusus yang menerapkan semantik replace pada opsi daftar alih-alih perilaku append bawaan ConfigurationBinder .NET:'
						},
						subItems: [
							{
								en: 'Enforced replace semantics across `AllowedHosts`, `AllowedOrigins`, `AllowedAdminHosts`, `OAuth.AllowedRedirectUriPatterns`, `Workspaces`, and per-workspace `ProtectedBranches` so removing default entries in `config.json` takes effect at runtime instead of silently retaining defaults, and nested `"Haspra"` overrides flat root values cleanly without appending.',
								id: 'Menerapkan semantik replace pada `AllowedHosts`, `AllowedOrigins`, `AllowedAdminHosts`, `OAuth.AllowedRedirectUriPatterns`, `Workspaces`, serta `ProtectedBranches` per-workspace agar penghapusan entri default di `config.json` benar-benar berlaku saat runtime alih-alih mempertahankan default secara diam-diam, dan seksi bersarang `"Haspra"` menimpa root datar dengan bersih tanpa menambah duplikasi.'
							},
							{
								en: 'Enforced fail-closed handling for explicit empty arrays `[]` and whitespace-only arrays (including `AllowedAdminHosts`), while preserving default allowlists when keys are omitted, set to JSON `null`, or shadowed by non-array scalar environment variables (such as `ASPNETCORE_ALLOWEDHOSTS=*`).',
								id: 'Menegakkan perilaku fail-closed untuk array kosong eksplisit `[]` dan array khusus spasi (termasuk `AllowedAdminHosts`), sambil tetap mempertahankan allowlist default apabila kunci dihilangkan, bernilai JSON `null`, atau tertimpa variabel lingkungan skalar non-array (seperti `ASPNETCORE_ALLOWEDHOSTS=*`).'
							}
						]
					}
				]
			},
			{
				category: 'fixed',
				items: [
					{
						lead: {
							en: 'Svelte 5 `each_key_duplicate` crashes & live SSE audit deduplication (`admin-ui/src/lib/`):',
							id: 'Crash `each_key_duplicate` Svelte 5 & deduplikasi log audit SSE langsung (`admin-ui/src/lib/`):'
						},
						text: {
							en: 'Eliminated duplicate keyed-loop crashes across `WorkspacesPanel`, `ApprovalQueue`, `WorkspaceModal`, and `AuditTerminal` using `dedupeStrings`, safe composite keys, and `AdminConsoleStore` deduplication by `entry.id` across `snapshot` and live SSE `audit_entry` events.',
							id: 'Menghilangkan crash keyed-loop duplikat pada `WorkspacesPanel`, `ApprovalQueue`, `WorkspaceModal`, dan `AuditTerminal` menggunakan `dedupeStrings`, kunci komposit aman, serta deduplikasi berdasarkan `entry.id` di `AdminConsoleStore` lintas event `snapshot` dan `audit_entry` SSE secara langsung.'
						}
					},
					{
						lead: {
							en: 'Legacy SQLite `protected_branches_json` hygiene & `config.json` reload normalization (`WorkspaceEntity`, `SetupWizardCommand`):',
							id: 'Higienitas `protected_branches_json` SQLite lama & normalisasi reload `config.json` (`WorkspaceEntity`, `SetupWizardCommand`):'
						},
						text: {
							en: 'Transparently normalized and deduplicated legacy duplicate `protected_branches_json` rows on read in `WorkspaceEntity.GetProtectedBranches()` and normalized reloaded `config.json` lists in `SetupWizardCommand`.',
							id: 'Menormalisasi dan menghapus duplikasi baris `protected_branches_json` lama secara transparan saat dibaca di `WorkspaceEntity.GetProtectedBranches()` serta menormalisasi daftar `config.json` yang dimuat ulang pada `SetupWizardCommand`.'
						}
					},
					{
						lead: {
							en: 'Defensive native `<dialog>` close & initial loading placeholders (`admin-ui/src/lib/components/`):',
							id: 'Penutupan `<dialog>` native defensif & placeholder loading awal (`admin-ui/src/lib/components/`):'
						},
						text: {
							en: 'Added defensive native `dialog.close()` handling across all 5 `<dialog>` modals (`WorkspaceModal`, `SdlcBundleModal`, `GeminiSkillModal`, `RevokeConfirmModal`, `SecretRevealModal`) and replaced initial `0` counter flashes with `...` placeholders while `store.state === null`.',
							id: 'Menambahkan penanganan `dialog.close()` native secara defensif di seluruh 5 modal `<dialog>` (`WorkspaceModal`, `SdlcBundleModal`, `GeminiSkillModal`, `RevokeConfirmModal`, `SecretRevealModal`) serta mengganti kedipan angka `0` awal dengan placeholder `...` selama `store.state === null`.'
						}
					}
				]
			},
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Dashboard panel fault isolation with `<svelte:boundary>` (`admin-ui/src/App.svelte`):',
							id: 'Isolasi kegagalan panel dasbor dengan `<svelte:boundary>` (`admin-ui/src/App.svelte`):'
						},
						text: {
							en: 'Isolated all 5 dashboard panels in independent `<svelte:boundary>` wrappers with per-panel retry UI and `console.error` diagnostics so a runtime failure in one panel never takes down the rest of the Admin Console.',
							id: 'Mengisolasi seluruh 5 panel dasbor di dalam pembungkus `<svelte:boundary>` independen dilengkapi UI coba ulang per-panel dan diagnostik `console.error` agar kegagalan runtime di satu panel tidak melumpuhkan bagian Konsol Admin lainnya.'
						}
					},
					{
						lead: {
							en: 'Centralized default protected branches & explicit empty-list seeding (`WorkspaceSeedOptions`, `DbFirstSchemaInitializer`, `WorkspaceCrudSlices`, `SetupWizardCommand`):',
							id: 'Sentralisasi branch terlindungi default & seeding daftar kosong eksplisit (`WorkspaceSeedOptions`, `DbFirstSchemaInitializer`, `WorkspaceCrudSlices`, `SetupWizardCommand`):'
						},
						text: {
							en: 'Centralized `WorkspaceSeedOptions.DefaultProtectedBranches` (`["main", "master", "production"]`) across Core and CLI while respecting explicit empty `protectedBranches: []` arrays during workspace seeding.',
							id: 'Memusatkan `WorkspaceSeedOptions.DefaultProtectedBranches` (`["main", "master", "production"]`) di Core dan CLI sambil tetap menghormati array kosong eksplisit `protectedBranches: []` saat proses seeding workspace.'
						}
					},
					{
						lead: {
							en: 'Expanded automated test suite & `v1.0.6` release metadata sync:',
							id: 'Perluasan suite tes otomatis & sinkronisasi metadata rilis `v1.0.6`:'
						},
						text: {
							en: 'Added regression tests across `HaspraOptionsBindingTests` and `AdminApiAndSseTests` (expanding the automated suite to `629/629` passing tests) and synced `v1.0.6` version metadata (`HaspraVersion.FallbackVersion`, `admin-ui`, `website`, static demo) and the bilingual `/changelog` catalog.',
							id: 'Menambahkan tes regresi pada `HaspraOptionsBindingTests` dan `AdminApiAndSseTests` (memperluas suite otomatis menjadi `629/629` tes lolos) serta menyinkronkan metadata versi `v1.0.6` (`HaspraVersion.FallbackVersion`, `admin-ui`, `website`, demo statis) dan katalog dwibahasa `/changelog`.'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.0.5',
		version: 'v1.0.5',
		date: '2026-12-22',
		tests: '616/616',
		badges: ['security'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.0.5`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.0.4...v1.0.5`,
		compareLabel: 'v1.0.4...v1.0.5',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.0.5/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Embedded Admin UI (:5101) Migration to Vite 6 + Svelte 5 + Tailwind CSS v4 & Deterministic CI Artifact Pipeline',
			id: 'Migrasi Embedded Admin UI (:5101) ke Vite 6 + Svelte 5 + Tailwind CSS v4 & Pipeline Artefak CI Deterministik'
		},
		groups: [
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Embedded Admin UI (`:5101`) migrated to Vite 6 + Svelte 5 Runes + Tailwind CSS v4 (`admin-ui/`, `AdminApiEndpoints`, `Haspra.Host.csproj`):',
							id: 'Migrasi Embedded Admin UI (`:5101`) ke Vite 6 + Svelte 5 Runes + Tailwind CSS v4 (`admin-ui/`, `AdminApiEndpoints`, `Haspra.Host.csproj`):'
						},
						text: {
							en: 'Migrated the localhost Admin Console to a typed Svelte 5 + Tailwind CSS v4 frontend compiled into 3 embedded assets with fail-fast MSBuild verification:',
							id: 'Memigrasikan Konsol Admin localhost ke frontend Svelte 5 + Tailwind CSS v4 bertipe ketat yang dikompilasi menjadi 3 aset tertanam dengan verifikasi MSBuild fail-fast:'
						},
						subItems: [
							{
								en: 'Ported the local Admin Console (Live Console, Workspaces & Security, all 5 native `<dialog>` modals, keyboard shortcuts `A`/`S`/`R`, desktop notifications, and theme persistence) to a typed Svelte 5 (`^5.63.0`, Runes & imperative `mount()`) + Tailwind CSS v4 + TypeScript codebase in `admin-ui/` with 1:1 visual/functional parity and zero breaking changes to `/admin/api/*` REST endpoints or `/admin/api/stream` SSE events.',
								id: 'Memindahkan Konsol Admin lokal (Live Console, Workspaces & Security, seluruh 5 modal `<dialog>` native, pintasan papan ketik `A`/`S`/`R`, notifikasi desktop, serta persistensi tema) ke basis kode Svelte 5 (`^5.63.0`, Runes & `mount()` imperatif) + Tailwind CSS v4 + TypeScript di `admin-ui/` dengan paritas visual/fungsional 1:1 tanpa perubahan yang memutus endpoint REST `/admin/api/*` maupun event SSE `/admin/api/stream`.'
							},
							{
								en: 'Compiled deterministically into 3 `.gitignore`d embedded assets in `src/Haspra.Host/wwwroot/` (`index.html` with `crossorigin` stripped, `css/app.css`, `js/app.js`), untracked all 17 legacy `wwwroot/*` files from Git, preserved `<Content Remove="wwwroot\\**" />` (zero loose `wwwroot/` in published bundles), and added the fail-fast `VerifyEmbeddedAdminUi` (`HASPRA001`) MSBuild target for fresh clones.',
								id: 'Dikompilasi secara deterministik menjadi 3 aset tertanam yang di-`.gitignore` di `src/Haspra.Host/wwwroot/` (`index.html` tanpa atribut `crossorigin`, `css/app.css`, `js/app.js`), melepas pelacakan Git atas seluruh 17 file `wwwroot/*` lama, mempertahankan `<Content Remove="wwwroot\\**" />` (tanpa file lepas `wwwroot/` di bundel rilis), serta menambahkan target MSBuild fail-fast `VerifyEmbeddedAdminUi` (`HASPRA001`) untuk klon baru.'
							}
						]
					},
					{
						lead: {
							en: 'Release version bump & documentation sync (`v1.0.5`):',
							id: 'Pembaruan versi rilis & sinkronisasi dokumentasi (`v1.0.5`):'
						},
						text: {
							en: 'Updated `HaspraVersion.FallbackVersion`, `admin-ui` & `website` metadata (`package.json`, `package-lock.json`, `APP_VERSION`, static demo), build-from-source docs (`AGENTS.md`, `README.md`, `README.id.md`, `docs/Haspra Specification.md`, `docs/Haspra Prototype Documentation.md`), and the bilingual `/changelog` catalog to `v1.0.5`.',
							id: 'Memperbarui `HaspraVersion.FallbackVersion`, metadata `admin-ui` & `website` (`package.json`, `package-lock.json`, `APP_VERSION`, demo statis), dokumentasi build dari sumber (`AGENTS.md`, `README.md`, `README.id.md`, `docs/Haspra Specification.md`, `docs/Haspra Prototype Documentation.md`), serta katalog dwibahasa `/changelog` ke `v1.0.5`.'
						}
					}
				]
			},
			{
				category: 'added',
				items: [
					{
						lead: {
							en: 'Single-build Admin UI CI & Release artifact pipeline (`.github/workflows/ci.yml`, `.github/workflows/release.yml`):',
							id: 'Pipeline artefak CI & Release Admin UI sekali bangun (`.github/workflows/ci.yml`, `.github/workflows/release.yml`):'
						},
						text: {
							en: 'Added a SHA-256-compatible `build-admin-ui` job (`npm ci`, `npm run check`, `npm run build`, 3-file & zero-`crossorigin` check) uploading `admin-ui-wwwroot` to `.NET` `test` and `publish` jobs, added explicit Node.js 22 setup in `release.yml` `test`, and scoped the final `release` job with `pattern: haspra-*` so intermediate UI artifacts are never attached to GitHub Releases. All workflow actions remain 40-char commit-SHA pinned.',
							id: 'Menambahkan job `build-admin-ui` yang kompatibel dengan SHA-256 (`npm ci`, `npm run check`, `npm run build`, pengecekan 3 file & nol `crossorigin`) yang mengunggah `admin-ui-wwwroot` ke job `.NET` `test` dan `publish`, menambahkan setup Node.js 22 eksplisit pada job `test` di `release.yml`, serta membatasi job `release` akhir dengan `pattern: haspra-*` agar artefak UI perantara tidak pernah terlampir di GitHub Releases. Seluruh aksi workflow tetap di-pin ke commit SHA 40 karakter.'
						}
					}
				]
			},
			{
				category: 'fixed',
				items: [
					{
						lead: {
							en: 'Svelte 5 `{@attach}` modal lifecycle, failed-`PUT` dropdown rollback & ring-buffer auto-scroll (`admin-ui/src/lib/`):',
							id: 'Siklus hidup modal Svelte 5 `{@attach}`, rollback dropdown saat `PUT` gagal & auto-scroll ring-buffer (`admin-ui/src/lib/`):'
						},
						text: {
							en: 'Wrapped reactive reads inside `untrack(...)` across all `<dialog>` attachments (`SdlcBundleModal`, `GeminiSkillModal`, `WorkspaceModal`, `SecretRevealModal`) so background SSE `store.state` updates and clipboard-fallback opens never trigger premature `dialog.close()`; added `<select>` value rollback on failed `PUT /admin/api/workspaces/{alias}` in `WorkspacesPanel`; and keyed `AuditTerminal` auto-scroll on head entry ID (`filteredLogs[0]?.id`) so live scrolling continues past the 200-entry ring buffer cap.',
							id: 'Membungkus pembacaan reaktif di dalam `untrack(...)` di seluruh attachment `<dialog>` (`SdlcBundleModal`, `GeminiSkillModal`, `WorkspaceModal`, `SecretRevealModal`) agar pembaruan SSE `store.state` di latar belakang dan fallback clipboard tidak pernah memicu `dialog.close()` prematur; menambahkan rollback nilai `<select>` saat `PUT /admin/api/workspaces/{alias}` gagal di `WorkspacesPanel`; serta mengikat auto-scroll `AuditTerminal` pada ID entri teratas (`filteredLogs[0]?.id`) agar gulir otomatis tetap aktif melampaui batas ring buffer 200 entri.'
						}
					}
				]
			},
			{
				category: 'security',
				items: [
					{
						lead: {
							en: 'Embedded asset allowlist reduction & bundle hardening (`AdminApiEndpoints`, `EmbeddedAdminUiTests`):',
							id: 'Pengurangan allowlist aset tertanam & penguatan bundel (`AdminApiEndpoints`, `EmbeddedAdminUiTests`):'
						},
						text: {
							en: 'Shrunk `EmbeddedAdminAssetCatalog` on `:5101` to 2 explicit assets (`css/app.css`, `js/app.js`) rejecting legacy asset paths with `404`, switched per-boot CSP `<script nonce>` injection to `/admin/assets/js/app.js`, and enforced zero `crossorigin`/inline `<script>`/`{@html}`/`innerHTML`/external CDN or network URLs across compiled assets (`616/616` xUnit tests passing).',
							id: 'Memperkecil `EmbeddedAdminAssetCatalog` pada `:5101` menjadi 2 aset eksplisit (`css/app.css`, `js/app.js`) yang menolak path aset lama dengan `404`, mengalihkan injeksi CSP `<script nonce>` per-boot ke `/admin/assets/js/app.js`, serta menegakkan nol `crossorigin`/inline `<script>`/`{@html}`/`innerHTML`/CDN eksternal atau URL jaringan di seluruh aset hasil kompilasi (`616/616` tes xUnit lolos).'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.0.4',
		version: 'v1.0.4',
		date: '2026-12-21',
		tests: '616/616',
		badges: ['security'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.0.4`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.0.3...v1.0.4`,
		compareLabel: 'v1.0.3...v1.0.4',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.0.4/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Bundle-Agnostic SDLC Discovery, Embedded Gemini Web Skill Onboarding & Defense-in-Depth Hardening',
			id: 'Discovery SDLC Bundle-Agnostic, Onboarding Skill Gemini Web Tertanam & Penguatan Defense-in-Depth'
		},
		groups: [
			{
				category: 'added',
				items: [
					{
						lead: {
							en: 'Bundle-agnostic MCP `ServerInstructions` & dynamic SDLC catalog discovery (`HaspraHostEntryPoint`, `HaspraMcpTools`, `LoadSdlcContextSlice`, `SdlcBundleLayoutResolver`):',
							id: 'MCP `ServerInstructions` bundle-agnostic & discovery katalog SDLC dinamis (`HaspraHostEntryPoint`, `HaspraMcpTools`, `LoadSdlcContextSlice`, `SdlcBundleLayoutResolver`):'
						},
						text: {
							en: 'Enabled remote MCP clients to discover workspaces and inspect any linked SDLC bundle dynamically without hardcoded filenames or local paths:',
							id: 'Memungkinkan klien MCP jarak jauh menemukan workspace dan memeriksa bundel SDLC tertaut secara dinamis tanpa nama file atau path lokal yang di-hardcode:'
						},
						subItems: [
							{
								en: 'Published bundle-agnostic `ServerInstructions` during MCP `initialize` guiding remote clients to discover workspaces via `list_workspaces`, navigate within the 8.8 KB UTF-8 budget (`batch_search` -> `quick_outline` -> `read_slices`), and inspect any linked SDLC bundle dynamically without hardcoded filenames or local paths.',
								id: 'Menerbitkan `ServerInstructions` bundle-agnostic saat MCP `initialize` untuk memandu klien jarak jauh menemukan workspace melalui `list_workspaces`, menavigasi dalam anggaran 8,8 KB UTF-8 (`batch_search` -> `quick_outline` -> `read_slices`), serta memeriksa bundel SDLC tertaut secara dinamis tanpa nama file atau path lokal yang di-hardcode.'
							},
							{
								en: 'Extended `load_sdlc_context` with `category: "catalog"` (optional `name`) backed by `SdlcBundleLayoutResolver.DiscoverContextCatalog`, returning sorted, case-insensitively deduplicated `agents`, `rules`, `skills`, and `hasVerifyGate` across flat, monorepo, and installed layouts with 8.8 KB UTF-8 inline budget + `spillId` pagination (`silent_skip` when unconfigured).',
								id: 'Memperluas `load_sdlc_context` dengan `category: "catalog"` (opsional `name`) berbasis `SdlcBundleLayoutResolver.DiscoverContextCatalog`, mengembalikan `agents`, `rules`, `skills`, dan `hasVerifyGate` yang terurut serta bebas duplikat case-insensitive di lintas tata letak flat, monorepo, dan terinstal dengan anggaran inline 8,8 KB UTF-8 + paginasi `spillId` (`silent_skip` saat belum dikonfigurasi).'
							}
						]
					},
					{
						lead: {
							en: 'Offline embedded Gemini Web Skill onboarding (`docs/skills/haspra-workspace-lead.md`, `EmbeddedSkillTemplateProvider`, `AdminApiEndpoints`, Admin UI `:5101`):',
							id: 'Onboarding Gemini Web Skill tertanam offline (`docs/skills/haspra-workspace-lead.md`, `EmbeddedSkillTemplateProvider`, `AdminApiEndpoints`, Admin UI `:5101`):'
						},
						text: {
							en: 'Shipped a canonical offline skill template inside the host binary with 1-click copy and preview controls in the local Admin Console:',
							id: 'Menyertakan templat skill offline kanonis di dalam biner host lengkap dengan tombol salin 1-klik dan pratinjau di Konsol Admin lokal:'
						},
						subItems: [
							{
								en: 'Added canonical bundle-agnostic skill template (`haspra-workspace-lead.md`) embedded directly into `Haspra.Host` as an offline `EmbeddedResource` (zero loose files in release bundles) and served via localhost-only `GET /admin/api/settings/gemini-skill` (`404` on `:5100`, `403` on `Sec-Fetch-Site: cross-site`, `Cache-Control: no-store`, `CORP: same-origin`).',
								id: 'Menambahkan templat skill kanonis bundle-agnostic (`haspra-workspace-lead.md`) yang ditanam langsung ke `Haspra.Host` sebagai `EmbeddedResource` offline (tanpa file lepas di bundle rilis) dan disajikan melalui endpoint khusus localhost `GET /admin/api/settings/gemini-skill` (`404` pada `:5100`, `403` pada `Sec-Fetch-Site: cross-site`, `Cache-Control: no-store`, `CORP: same-origin`).'
							},
							{
								en: 'Added 1-click Copy Skill (with automatic modal highlight fallback when Clipboard API is unavailable) and Preview modal (`#dlg-gemini-skill`, with copy-button loading guard) on the Gemini Web OAuth 2.1 Connector card in `:5101`.',
								id: 'Menambahkan tombol 1-klik Copy Skill (dengan fallback sorotan modal otomatis saat Clipboard API tidak tersedia) dan modal Preview (`#dlg-gemini-skill`, dengan guard loading pada tombol salin) pada kartu Gemini Web OAuth 2.1 Connector di `:5101`.'
							}
						]
					},
					{
						lead: {
							en: 'Expanded security & onboarding test coverage + local Gitleaks hygiene:',
							id: 'Perluasan cakupan tes keamanan & onboarding + higienitas Gitleaks lokal:'
						},
						text: {
							en: 'Added 12 xUnit tests across `ReadOnlyToolsAndSpillTests`, `PathAndSecretGuardTests`, `DualPortAndAuthTests`, `AdminApiAndSseTests`, and `EmbeddedAdminUiTests` (total suite: `616/616 passing`), plus `.gitleaks.toml` for clean `--no-git` local secret scans.',
							id: 'Menambahkan 12 tes xUnit pada `ReadOnlyToolsAndSpillTests`, `PathAndSecretGuardTests`, `DualPortAndAuthTests`, `AdminApiAndSseTests`, dan `EmbeddedAdminUiTests` (total suite: `616/616 lolos`), serta `.gitleaks.toml` untuk pemindaian rahasia lokal `--no-git` yang bersih.'
						}
					}
				]
			},
			{
				category: 'security',
				items: [
					{
						lead: {
							en: 'Defense-in-depth `OutputRedactor` ReDoS & fail-closed timeout hardening (`OutputRedactor`):',
							id: 'Penguatan ReDoS berlapis & timeout fail-closed `OutputRedactor` (`OutputRedactor`):'
						},
						text: {
							en: 'Replaced redundant `RegexOptions.Compiled` across all 4 `[GeneratedRegex]` patterns with `RegexOptions.CultureInvariant` and `matchTimeoutMilliseconds: 2000`, made `AuthBearerRegex` whitespace atomic, bounded private key header labels (`[A-Z0-9 ]{0,40}`) and body scans (`(?:(?!-----BEGIN )[\\s\\S]){0,65536}?`) to guarantee linear O(N) scanning without O(N^2) backtracking on repeated unclosed headers, and caught `RegexMatchTimeoutException` fail-closed returning `"[REDACTED]"`.',
							id: 'Mengganti `RegexOptions.Compiled` yang redundan di seluruh 4 pola `[GeneratedRegex]` dengan `RegexOptions.CultureInvariant` dan `matchTimeoutMilliseconds: 2000`, menjadikan spasi `AuthBearerRegex` atomik, membatasi label header private key (`[A-Z0-9 ]{0,40}`) dan pemindaian bodi (`(?:(?!-----BEGIN )[\\s\\S]){0,65536}?`) guna menjamin pemindaian linear O(N) tanpa backtracking O(N^2) pada header tak tertutup berulang, serta menangkap `RegexMatchTimeoutException` secara fail-closed dengan mengembalikan `"[REDACTED]"`.'
						}
					},
					{
						lead: {
							en: 'Bounded `.gitignore` parsing & zero-JIT dynamic rules (`NestedGitIgnoreMatcher`):',
							id: 'Parsing `.gitignore` terbatas & aturan dinamis tanpa JIT (`NestedGitIgnoreMatcher`):'
						},
						text: {
							en: 'Replaced unbounded `File.ReadAllLines` with chunked bounded streaming (`MaxGitIgnoreFileBytes = 256 KiB` pre-check + streaming cap), capped total compiled rules at `MaxRulesPerWorkspace = 4,000` with accurate loaded `FileCount`, removed `RegexOptions.Compiled` from dynamic per-rule regexes to eliminate IL/JIT bloat, and collapsed `***+` -> `**` in `BuildRegex`.',
							id: 'Mengganti `File.ReadAllLines` tanpa batas dengan streaming potongan terbatas (pra-cek `MaxGitIgnoreFileBytes = 256 KiB` + batas streaming), membatasi total aturan terkompilasi pada `MaxRulesPerWorkspace = 4.000` dengan `FileCount` termuat yang akurat, menghapus `RegexOptions.Compiled` dari regex dinamis per-aturan untuk menghilangkan pembengkakan IL/JIT, serta menyederhanakan `***+` -> `**` pada `BuildRegex`.'
						}
					},
					{
						lead: {
							en: 'Catalog root guard, canonical secret filtering & bounded SDLC markdown reads (`LoadSdlcContextSlice`, `SdlcBundleLayoutResolver`):',
							id: 'Penjaga akar katalog, penyaringan rahasia kanonis & pembacaan markdown SDLC terbatas (`LoadSdlcContextSlice`, `SdlcBundleLayoutResolver`):'
						},
						text: {
							en: 'Enforced `pathGuard.ValidateWorkspaceRootPath` in `HandleCatalogAsync` (Gate 2 parity with `agent`/`rule`/`skill`), added `IsContainedNonSecretFile` to re-check `isSecretRelativePath` against canonical relative paths after internal symlink/junction resolution, and replaced unbounded `File.ReadAllTextAsync` with streaming `ReadBoundedUtf8TextAsync` capped at `SpillCache.MaxFileBytes` (returning `PAYLOAD_TOO_LARGE`, Gate 5).',
							id: 'Menegakkan `pathGuard.ValidateWorkspaceRootPath` pada `HandleCatalogAsync` (paritas Gate 2 dengan `agent`/`rule`/`skill`), menambahkan `IsContainedNonSecretFile` untuk memeriksa ulang `isSecretRelativePath` terhadap path relatif kanonis setelah resolusi symlink/junction internal, serta mengganti `File.ReadAllTextAsync` tanpa batas dengan streaming `ReadBoundedUtf8TextAsync` yang dibatasi pada `SpillCache.MaxFileBytes` (mengembalikan `PAYLOAD_TOO_LARGE`, Gate 5).'
						}
					}
				]
			},
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Bilingual documentation sync & release version bump (`v1.0.4`):',
							id: 'Sinkronisasi dokumentasi dwibahasa & pembaruan versi rilis (`v1.0.4`):'
						},
						text: {
							en: 'Updated EN/ID docs (`README.md`, `README.id.md`, `docs/Haspra Specification.md`, `docs/{en,id}/installation-and-usage.md`, website docs), `HaspraVersion.FallbackVersion`, website metadata (`APP_VERSION`, `package.json`, static demo), and the bilingual `/changelog` catalog to `v1.0.4`.',
							id: 'Memperbarui dokumentasi EN/ID (`README.md`, `README.id.md`, `docs/Haspra Specification.md`, `docs/{en,id}/installation-and-usage.md`, dokumentasi situs web), `HaspraVersion.FallbackVersion`, metadata situs web (`APP_VERSION`, `package.json`, demo statis), serta katalog dwibahasa `/changelog` ke `v1.0.4`.'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.0.3',
		version: 'v1.0.3',
		date: '2026-12-20',
		tests: '604/604',
		badges: ['security'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.0.3`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.0.2...v1.0.3`,
		compareLabel: 'v1.0.2...v1.0.3',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.0.3/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Availability Hardening (ReDoS, Bounded Streaming I/O, TOCTOU) & CI Action SHA Pinning',
			id: 'Penguatan Ketersediaan (ReDoS, Streaming I/O Terbatas, TOCTOU) & Pinning SHA Aksi CI'
		},
		groups: [
			{
				category: 'security',
				items: [
					{
						lead: {
							en: 'Outline extractor ReDoS & unbounded read hardening (`OutlineExtractor`):',
							id: 'Penguatan ReDoS & pembacaan terbatas ekstraktor outline (`OutlineExtractor`):'
						},
						text: {
							en: 'Eliminated catastrophic regex backtracking and unbounded file allocations when outlining adversarial or oversized source files:',
							id: 'Menghilangkan backtracking regex katastropik dan alokasi pembacaan file tanpa batas saat mengekstrak outline file sumber yang adversial atau berukuran sangat besar:'
						},
						subItems: [
							{
								en: 'Rewrote all 9 `[GeneratedRegex]` patterns with `RegexOptions.CultureInvariant`, `matchTimeoutMilliseconds: 100`, atomic whitespace groups (`(?>[ \\t]*)` / `(?>[ \\t]+)`), and non-backtracking C# modifier/return-type matching to eliminate catastrophic backtracking on whitespace-heavy lines while preserving interface methods, generic comma return types, and `partial` declarations (with statement-keyword false-positive guards).',
								id: 'Menulis ulang seluruh 9 pola `[GeneratedRegex]` dengan `RegexOptions.CultureInvariant`, `matchTimeoutMilliseconds: 100`, grup spasi atomik (`(?>[ \\t]*)` / `(?>[ \\t]+)`), serta pencocokan modifier/return-type C# tanpa backtracking untuk menghilangkan backtracking katastropik pada baris padat spasi sambil tetap menjaga metode interface, tipe kembalian generik berkoma, dan deklarasi `partial` (dengan penjaga false-positive kata kunci pernyataan).'
							},
							{
								en: 'Routed every match through `TryMatchSafe` (`MaxRegexLineChars = 4,096` guard + fail-closed `RegexMatchTimeoutException` catch) and replaced unbounded `File.ReadAllLinesAsync` with surrogate-pair-safe, UTF-8 byte-bounded chunked streaming (`ReadBoundedLinesAsync`, default `2 MiB` cap, `MaxOutlineLineChars = 32,768`).',
								id: 'Mengarahkan setiap pencocokan melalui `TryMatchSafe` (batas `MaxRegexLineChars = 4.096` + penangkapan fail-closed `RegexMatchTimeoutException`) dan mengganti `File.ReadAllLinesAsync` tanpa batas dengan streaming potongan berbatas byte UTF-8 yang aman terhadap surrogate pair (`ReadBoundedLinesAsync`, batas default `2 MiB`, `MaxOutlineLineChars = 32.768`).'
							}
						]
					},
					{
						lead: {
							en: 'GitHub Actions supply-chain commit SHA pinning (`.github/workflows/ci.yml`, `release.yml`, `pages.yml`):',
							id: 'Pinning commit SHA rantai pasok GitHub Actions (`.github/workflows/ci.yml`, `release.yml`, `pages.yml`):'
						},
						text: {
							en: 'Pinned all 12 `uses:` references (8 unique actions, including `softprops/action-gh-release` under `contents: write`) to verified 40-char commit SHAs resolved live from upstream tags with trailing patch-version comments (`# vX.Y.Z`).',
							id: 'Mem-pin seluruh 12 referensi `uses:` (8 aksi unik, termasuk `softprops/action-gh-release` dengan izin `contents: write`) ke commit SHA 40 karakter terverifikasi yang diambil langsung dari tag upstream beserta komentar versi patch (`# vX.Y.Z`).'
						}
					}
				]
			},
			{
				category: 'fixed',
				items: [
					{
						lead: {
							en: 'Chunked streaming & cumulative byte budget for `read_slices` (`ReadSlicesSlice`):',
							id: 'Streaming potongan & anggaran byte kumulatif untuk `read_slices` (`ReadSlicesSlice`):'
						},
						text: {
							en: 'Replaced `StreamReader.ReadLineAsync` + `List<string>` accumulation with a `char[4096]` chunked UTF-8 streaming reader (surrogate-pair safe, exact `\\r`/`\\n`/`\\r\\n`/EOF fidelity, zero-allocation skip outside `[startLine..endLine]`) capped cumulatively across multi-slice batches at `SpillCache.MaxFileBytes` (default `2 MiB`) to prevent OOM spikes on huge single-line minified files while preserving unconditional Gate 2 path, existence, and binary checks on every slice.',
							id: 'Mengganti `StreamReader.ReadLineAsync` + akumulasi `List<string>` dengan pembaca streaming UTF-8 potongan `char[4096]` (aman terhadap surrogate pair, akurasi `\\r`/`\\n`/`\\r\\n`/EOF yang tepat, lewati tanpa alokasi di luar `[startLine..endLine]`) dengan batas kumulatif lintas batch multi-slice pada `SpillCache.MaxFileBytes` (default `2 MiB`) guna mencegah lonjakan OOM pada file minified satu baris berukuran besar sambil tetap menjaga validasi path Gate 2, keberadaan file, dan deteksi biner tanpa syarat pada setiap slice.'
						}
					},
					{
						lead: {
							en: 'Bounded streaming TOCTOU verification (`AtomicEditEngine`):',
							id: 'Verifikasi TOCTOU streaming terbatas (`AtomicEditEngine`):'
						},
						text: {
							en: 'Replaced unbounded `File.ReadAllBytesAsync` in `CommitAsync` Phase 1 and `ReadUtf8FileForEditAsync` with streaming bounded `ComputeBoundedFileSha256Async` (`IncrementalHash(SHA256)`, 8 KiB buffer) and `ReadBoundedFileBytesAsync`, failing fast with `ConflictModifiedOnDisk` (`retryable: true`) / `PayloadTooLarge` if a target file grows beyond `MaxEditFileBytes` (`2 MiB`) on disk.',
							id: 'Mengganti `File.ReadAllBytesAsync` tanpa batas pada `CommitAsync` Fase 1 dan `ReadUtf8FileForEditAsync` dengan `ComputeBoundedFileSha256Async` streaming terbatas (`IncrementalHash(SHA256)`, buffer 8 KiB) dan `ReadBoundedFileBytesAsync`, gagal cepat dengan `ConflictModifiedOnDisk` (`retryable: true`) / `PayloadTooLarge` apabila file target membesar melampaui `MaxEditFileBytes` (`2 MiB`) di disk.'
						}
					}
				]
			},
			{
				category: 'added',
				items: [
					{
						lead: {
							en: 'Availability & TOCTOU regression tests:',
							id: 'Tes regresi ketersediaan & TOCTOU:'
						},
						text: {
							en: 'Added 7 xUnit tests across `ReadOnlyToolsAndSpillTests` and `AtomicEditEngineTests` (total suite: `604/604 passing`), covering `OutlineExtractor` ReDoS resilience, bounded prefix extraction, C# symbol accuracy, `ReadSlices` CRLF/LF/surrogate chunk boundaries, single-line minified OOM cap, cumulative multi-slice cap with Gate 2 enforcement, and oversized TOCTOU conflict detection.',
							id: 'Menambahkan 7 tes xUnit pada `ReadOnlyToolsAndSpillTests` dan `AtomicEditEngineTests` (total suite: `604/604 lolos`), mencakup ketahanan ReDoS `OutlineExtractor`, ekstraksi prefiks terbatas, akurasi simbol C#, batas potongan CRLF/LF/surrogate `ReadSlices`, batas OOM file minified satu baris, batas kumulatif multi-slice dengan penegakan Gate 2, serta deteksi konflik TOCTOU untuk file melampaui batas ukuran.'
						}
					}
				]
			},
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Release version bump (`v1.0.3`):',
							id: 'Pembaruan versi rilis (`v1.0.3`):'
						},
						text: {
							en: 'Updated `HaspraVersion.FallbackVersion`, website metadata (`APP_VERSION`, `package.json`, static demo), and the bilingual `/changelog` catalog to `v1.0.3`.',
							id: 'Memperbarui `HaspraVersion.FallbackVersion`, metadata situs web (`APP_VERSION`, `package.json`, demo statis), serta katalog dwibahasa `/changelog` ke `v1.0.3`.'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.0.2',
		version: 'v1.0.2',
		date: '2026-12-20',
		tests: '597/597',
		badges: ['security'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.0.2`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.0.1...v1.0.2`,
		compareLabel: 'v1.0.1...v1.0.2',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.0.2/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Defense-in-Depth Security Hardening, Canonical Workspace Paths & SHA-256 PR CI',
			id: 'Penguatan Keamanan Berlapis, Kanonisasi Path Workspace & CI PR SHA-256'
		},
		groups: [
			{
				category: 'security',
				items: [
					{
						lead: {
							en: 'Gate 2 strict `git status` flag allowlist (`SdlcGuardrailBridge`):',
							id: 'Daftar izin flag `git status` ketat di Gate 2 (`SdlcGuardrailBridge`):'
						},
						text: {
							en: 'Enforced an Ordinal allowlist (`AllowedGitStatusReadOnlyFlags` plus short bundles of `s`/`b`/`z`) before `--` in `ValidateGitReadOnlyArgs`, blocking `-v`, `-vv`, `--verbose`, `-sv`, `-uv`, and unknown flags so `run_checks` cannot dump Hard Secret Denylist diffs or trigger untrusted `diff.<driver>.textconv` commands.',
							id: 'Menerapkan allowlist Ordinal (`AllowedGitStatusReadOnlyFlags` ditambah gabungan flag pendek `s`/`b`/`z`) sebelum `--` di `ValidateGitReadOnlyArgs`, memblokir `-v`, `-vv`, `--verbose`, `-sv`, `-uv`, dan flag tak dikenal agar `run_checks` tidak dapat membuang diff Hard Secret Denylist atau memicu perintah `diff.<driver>.textconv` tak tepercaya.'
						}
					},
					{
						lead: {
							en: 'Git defensive flags parity in `run_checks` (`ControlledProcessRunner`):',
							id: 'Paritas flag defensif Git pada `run_checks` (`ControlledProcessRunner`):'
						},
						text: {
							en: 'Prepended `GitContextService.BuildSafeGitArguments` (`--no-pager`, `-c core.fsmonitor=false`, `-c diff.external=`) automatically for `git` and `git.exe` invocations in `ResolveExecutableAndArguments`.',
							id: 'Menyisipkan `GitContextService.BuildSafeGitArguments` (`--no-pager`, `-c core.fsmonitor=false`, `-c diff.external=`) secara otomatis di awal argumen untuk pemanggilan `git` dan `git.exe` pada `ResolveExecutableAndArguments`.'
						}
					},
					{
						lead: {
							en: 'Unconditional Gate 2 workspace root guard (`SecurityGateBehavior`):',
							id: 'Validasi akar workspace Gate 2 tanpa syarat (`SecurityGateBehavior`):'
						},
						text: {
							en: 'Validated `pathGuard.ValidateWorkspaceRootPath(workspace.RootPath)` unconditionally on every workspace-targeted MCP request — including empty-`TargetRelativePaths` queries (`batch_search` / `git_status_diff` with `path: null`) — blocking repointed symlinks or legacy invalid rows.',
							id: 'Memvalidasi `pathGuard.ValidateWorkspaceRootPath(workspace.RootPath)` tanpa syarat pada setiap permintaan MCP bertarget workspace — termasuk kueri dengan `TargetRelativePaths` kosong (`batch_search` / `git_status_diff` dengan `path: null`) — untuk memblokir symlink yang diarahkan ulang atau baris lama yang tidak valid.'
						}
					},
					{
						lead: {
							en: 'Canonical workspace `root_path` persistence (`DbFirstSchemaInitializer`, `WorkspaceCrudSlices`, `CliCommandHandler`):',
							id: 'Persistensi `root_path` workspace kanonis (`DbFirstSchemaInitializer`, `WorkspaceCrudSlices`, `CliCommandHandler`):'
						},
						text: {
							en: 'Persisted `guard.ResolvedFullPath ?? Path.GetFullPath(...)` across initial seed, workspace create/update, and `check-config`, and added idempotent `CanonicalizeExistingWorkspacesAsync` on startup to normalize valid pre-existing symlink/junction rows on upgrade without crashing on invalid legacy rows.',
							id: 'Menyimpan `guard.ResolvedFullPath ?? Path.GetFullPath(...)` pada seed awal, pembuatan/pembaruan workspace, dan `check-config`, serta menambahkan `CanonicalizeExistingWorkspacesAsync` yang idempoten saat startup untuk menormalisasi baris symlink/junction lama yang valid saat upgrade tanpa crash pada baris lama yang tidak valid.'
						}
					}
				]
			},
			{
				category: 'fixed',
				items: [
					{
						lead: {
							en: 'Bounded guardrail stream lifecycle & Linux `EPIPE` resilience (`SdlcGuardrailBridge`):',
							id: 'Siklus hidup stream guardrail terbatas & ketahanan `EPIPE` Linux (`SdlcGuardrailBridge`):'
						},
						text: {
							en: 'Hardened guardrail subprocess stdio streaming, truncation reporting, and teardown lifecycle across platforms:',
							id: 'Memperkuat streaming stdio subproses guardrail, pelaporan pemotongan output, dan siklus pembersihan lintas platform:'
						},
						subItems: [
							{
								en: 'Replaced unbounded `ReadToEndAsync()` in `InvokeSdlcGuardrailsScriptAsync` with `ReadBoundedStreamAsync` (`MaxGuardrailStreamBytes = 64 KiB`), carrying trailing UTF-16 high surrogates across 4096-char chunk boundaries, draining streams to EOF to avoid pipe deadlock, failing closed (`GuardrailUnavailable`) on oversized stdout, and tagging truncated redacted stderr logs (`[truncated at 64 KiB]`).',
								id: 'Mengganti `ReadToEndAsync()` tanpa batas di `InvokeSdlcGuardrailsScriptAsync` dengan `ReadBoundedStreamAsync` (`MaxGuardrailStreamBytes = 64 KiB`), menjaga high surrogate UTF-16 di batas potongan 4096 karakter, menguras stream hingga EOF untuk mencegah pipe deadlock, gagal secara fail-closed (`GuardrailUnavailable`) saat stdout melampaui batas, serta menandai log stderr tersaring yang terpotong (`[truncated at 64 KiB]`).'
							},
							{
								en: 'Added non-cancellation `IOException` (`EPIPE`) handling on stdin write/flush/close for fast-exiting Linux child processes and observed `stdoutTask`/`stderrTask` cleanup before `proc.Dispose()` to prevent `UnobservedTaskException` races on timeout/cancellation.',
								id: 'Menambahkan penanganan `IOException` non-pembatalan (`EPIPE`) pada penulisan/flush/penutupan stdin untuk subproses Linux yang keluar cepat serta pembersihan `stdoutTask`/`stderrTask` teramati sebelum `proc.Dispose()` guna mencegah race `UnobservedTaskException` saat timeout atau pembatalan.'
							}
						]
					}
				]
			},
			{
				category: 'added',
				items: [
					{
						lead: {
							en: 'SHA-256 compatible PR & `main` CI workflow (`.github/workflows/ci.yml`):',
							id: 'Workflow CI PR & `main` kompatibel SHA-256 (`.github/workflows/ci.yml`):'
						},
						text: {
							en: 'Added automated `pull_request`, `push` (`main`), and `workflow_dispatch` CI checks (`Build & Test (ubuntu-latest)`, `Build & Test (windows-latest)`, `Website Check`) using `git init --object-format=sha256` checkout with strict `EXPECTED_SHA` verification, explicit Node 22 & .NET 10 setup, job timeouts, and PR-only concurrency cancellation.',
							id: 'Menambahkan pemeriksaan CI otomatis untuk `pull_request`, `push` (`main`), dan `workflow_dispatch` (`Build & Test (ubuntu-latest)`, `Build & Test (windows-latest)`, `Website Check`) memakai checkout `git init --object-format=sha256` dengan verifikasi `EXPECTED_SHA` ketat, pengaturan eksplisit Node 22 & .NET 10, batas waktu job, serta pembatalan konkurensi khusus PR.'
						}
					},
					{
						lead: {
							en: 'Expanded security & persistence test coverage:',
							id: 'Perluasan cakupan tes keamanan & persistensi:'
						},
						text: {
							en: 'Added 30 regression and integration tests across `GuardrailAndProcessRunnerTests` and `MediatorAndDatabaseTests` (total suite: `597/597 passing`), covering `git status` flag allowlist/blocklist, negative-control `core.fsmonitor` blocking, 64 KiB / surrogate-boundary stream caps, fast-exit `EPIPE` & timeout cleanup, symlink/junction canonicalization across seed/create/update/upgrade, empty-path `SecurityGateBehavior` rejection, and file/dangling symlink rejection (`<InternalsVisibleTo Include="Haspra.Tests" />` added to `Haspra.Security.csproj`).',
							id: 'Menambahkan 30 tes regresi dan integrasi pada `GuardrailAndProcessRunnerTests` dan `MediatorAndDatabaseTests` (total suite: `597/597 lolos`), mencakup allowlist/blocklist flag `git status`, pemblokiran kontrol negatif `core.fsmonitor`, batas stream 64 KiB / batas surrogate, penanganan fast-exit `EPIPE` & pembersihan timeout, kanonisasi symlink/junction di seed/create/update/upgrade, penolakan `SecurityGateBehavior` untuk path kosong, serta penolakan symlink file/menggantung (`<InternalsVisibleTo Include="Haspra.Tests" />` ditambahkan ke `Haspra.Security.csproj`).'
						}
					}
				]
			},
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Release version bump (`v1.0.2`):',
							id: 'Pembaruan versi rilis (`v1.0.2`):'
						},
						text: {
							en: 'Updated `HaspraVersion.FallbackVersion`, website metadata (`APP_VERSION`, `package.json`, static demo), and the bilingual `/changelog` catalog to `v1.0.2`.',
							id: 'Memperbarui `HaspraVersion.FallbackVersion`, metadata situs web (`APP_VERSION`, `package.json`, demo statis), serta katalog dwibahasa `/changelog` ke `v1.0.2`.'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.0.1',
		version: 'v1.0.1',
		date: '2026-12-20',
		tests: '567/567',
		badges: ['security'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.0.1`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.0.0...v1.0.1`,
		compareLabel: 'v1.0.0...v1.0.1',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.0.1/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Security Audit Hardening, Bounded Process I/O & UTF-8 Reliability',
			id: 'Penguatan Audit Keamanan, Pembatasan I/O Proses & Keandalan UTF-8'
		},
		groups: [
			{
				category: 'security',
				items: [
					{
						lead: {
							en: 'Git read-only command execution hardening (`GitContextService`):',
							id: 'Penguatan eksekusi perintah Git read-only (`GitContextService`):'
						},
						text: {
							en: 'Enforced global `--no-pager`, `-c core.fsmonitor=false`, and `-c diff.external=` on all Git invocations, plus `--no-ext-diff --no-textconv` on diff modes (`diff_unstaged`, `diff_staged`, `diff_stat`) to prevent untrusted `.git/config` or `.gitattributes` entries from executing external commands during read-only `git_status_diff` or branch checks.',
							id: 'Menerapkan flag global `--no-pager`, `-c core.fsmonitor=false`, dan `-c diff.external=` pada seluruh pemanggilan Git, ditambah `--no-ext-diff --no-textconv` pada mode diff (`diff_unstaged`, `diff_staged`, `diff_stat`) untuk mencegah entri `.git/config` atau `.gitattributes` tak tepercaya mengeksekusi perintah eksternal saat `git_status_diff` read-only atau pengecekan branch.'
						}
					},
					{
						lead: {
							en: 'Regex ReDoS & JIT leak protection (`CodeSearchEngine`, `NestedGitIgnoreMatcher`, `OAuth21Service`):',
							id: 'Perlindungan Regex ReDoS & kebocoran JIT (`CodeSearchEngine`, `NestedGitIgnoreMatcher`, `OAuth21Service`):'
						},
						text: {
							en: 'Hardened all dynamic pattern matchers with bounded match timeouts and fail-closed cancellation:',
							id: 'Memperkuat seluruh pencocok pola dinamis dengan batas waktu eksekusi dan pembatalan fail-closed:'
						},
						subItems: [
							{
								en: 'Removed per-request `RegexOptions.Compiled` in `CodeSearchEngine` (`GlobToRegex` and `ExecuteManagedFallbackSearch`), collapsed redundant `***+` runs in globs, added a `100ms` timeout on glob matching, and made `ExecuteManagedFallbackSearch` abort the entire parallel scan fail-closed (`loopState.Stop()`) on `RegexMatchTimeoutException`.',
								id: 'Menghapus `RegexOptions.Compiled` per-request di `CodeSearchEngine` (`GlobToRegex` dan `ExecuteManagedFallbackSearch`), meringkas pola berulang `***+` di glob, menambahkan timeout `100ms`, serta membuat `ExecuteManagedFallbackSearch` menghentikan seluruh scan paralel secara fail-closed (`loopState.Stop()`) saat terjadi `RegexMatchTimeoutException`.'
							},
							{
								en: 'Added a `100ms` match timeout with fail-closed `RegexMatchTimeoutException` handling in `NestedGitIgnoreMatcher`.',
								id: 'Menambahkan timeout pencocokan `100ms` dengan penanganan fail-closed `RegexMatchTimeoutException` pada `NestedGitIgnoreMatcher`.'
							},
							{
								en: 'Collapsed repeated `**` wildcards and enforced a `100ms` timeout with fail-closed rejection in `OAuth21Service.MatchesRedirectPattern`.',
								id: 'Meringkas wildcard `**` berulang dan menerapkan timeout `100ms` dengan penolakan fail-closed di `OAuth21Service.MatchesRedirectPattern`.'
							}
						]
					},
					{
						lead: {
							en: 'Trusted proxy check for `X-Forwarded-Proto` (`HaspraMcpBearerAuthenticationHandler`, `OAuthEndpoints`):',
							id: 'Pemeriksaan proxy tepercaya untuk `X-Forwarded-Proto` (`HaspraMcpBearerAuthenticationHandler`, `OAuthEndpoints`):'
						},
						text: {
							en: 'Added `IsSecureRequest(HttpContext)` so `X-Forwarded-Proto: https` is honored only when the direct TCP peer is loopback (matching `ForwardedHeadersOptions.KnownProxies`), preventing spoofed external headers from influencing OAuth cookie flags.',
							id: 'Menambahkan `IsSecureRequest(HttpContext)` agar header `X-Forwarded-Proto: https` hanya dipercaya saat peer TCP langsung adalah loopback (sesuai `ForwardedHeadersOptions.KnownProxies`), mencegah pemalsuan header eksternal memengaruhi flag cookie OAuth.'
						}
					},
					{
						lead: {
							en: 'Zero raw exception / secret leakage in logs and tool errors:',
							id: 'Nol kebocoran exception mentah / rahasia di log dan error tool:'
						},
						text: {
							en: 'Scrubbed `ex.GetBaseException().Message` (and guardrail `stderr`) via `IOutputRedactor` and stopped passing raw `Exception` instances to error/warning loggers across `ControlledProcessRunner`, `AtomicEditEngine` (commit & rollback), `AuditBehavior`, `LoopBreaker`, `OAuth21Service`, `SecretsFileWatcherHostedService`, and `SdlcGuardrailBridge` — preserving inner root-cause diagnosability (e.g. SQLite errors inside `DbUpdateException`) without exposing tokens.',
							id: 'Menyaring `ex.GetBaseException().Message` (serta `stderr` guardrail) lewat `IOutputRedactor` dan menghentikan pengiriman objek `Exception` mentah ke logger di `ControlledProcessRunner`, `AtomicEditEngine` (commit & rollback), `AuditBehavior`, `LoopBreaker`, `OAuth21Service`, `SecretsFileWatcherHostedService`, dan `SdlcGuardrailBridge` — menjaga diagnosa akar masalah (mis. error SQLite di dalam `DbUpdateException`) tanpa membocorkan token.'
						}
					}
				]
			},
			{
				category: 'fixed',
				items: [
					{
						lead: {
							en: 'Bounded process I/O & UTF-8 decoding (`CodeSearchEngine`, `GitContextService`):',
							id: 'Pembatasan I/O proses & dekoding UTF-8 (`CodeSearchEngine`, `GitContextService`):'
						},
						text: {
							en: 'Prevented memory spikes, mojibake, and zombie subprocesses across search and Git tooling:',
							id: 'Mencegah lonjakan memori, mojibake, dan subproses zombie pada tool pencarian dan Git:'
						},
						subItems: [
							{
								en: 'Replaced unbounded `ReadToEndAsync()` with bounded streaming UTF-8 readers (`MaxCapturedOutputBytes` / `MaxRipgrepCaptureBytes` default `2 MiB`, `MaxRipgrepLineChars` `32,768` chars, `64 KiB` stderr cap) and explicit `Encoding.UTF8` stdio streams to prevent OOM spikes and Windows codepage mojibake.',
								id: 'Mengganti `ReadToEndAsync()` tanpa batas dengan pembaca stream UTF-8 terbatas (`MaxCapturedOutputBytes` / `MaxRipgrepCaptureBytes` default `2 MiB`, `MaxRipgrepLineChars` `32.768` karakter, batas stderr `64 KiB`) serta stream stdio `Encoding.UTF8` eksplisit untuk mencegah lonjakan OOM dan mojibake codepage Windows.'
							},
							{
								en: 'Replaced unbounded `File.ReadAllLines()` in `CodeSearchEngine.ExecuteManagedFallbackSearch` with bounded line streaming (`ReadBoundedFileLines`).',
								id: 'Mengganti `File.ReadAllLines()` tanpa batas pada `CodeSearchEngine.ExecuteManagedFallbackSearch` dengan streaming baris terbatas (`ReadBoundedFileLines`).'
							},
							{
								en: 'Added bounded `WaitForExitAsync(1s)` reaping after `proc.Kill(entireProcessTree: true)` in both `CodeSearchEngine` and `GitContextService` to prevent lingering Windows handles / POSIX zombies on early stop or timeout.',
								id: 'Menambahkan reaping terbatas `WaitForExitAsync(1s)` setelah `proc.Kill(entireProcessTree: true)` di `CodeSearchEngine` dan `GitContextService` guna mencegah handle Windows tertahan atau proses zombie POSIX saat berhenti dini atau timeout.'
							}
						]
					}
				]
			},
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Repository hygiene (`.gitignore`):',
							id: 'Kebersihan repositori (`.gitignore`):'
						},
						text: {
							en: 'Ignored local demo workspace `video-studio/` and legacy untracked `docs/Haspra Installation & Usage Guide.md`.',
							id: 'Mengabaikan workspace demo lokal `video-studio/` dan dokumen lama `docs/Haspra Installation & Usage Guide.md`.'
						}
					},
					{
						lead: {
							en: 'Test coverage:',
							id: 'Cakupan pengujian:'
						},
						text: {
							en: 'Added 12 security and reliability regression tests across `ReadOnlyToolsAndSpillTests`, `GuardrailAndProcessRunnerTests`, and `OAuth21AndTokenRotationTests` (total suite: `567/567 passing`).',
							id: 'Menambahkan 12 tes regresi keamanan dan keandalan pada `ReadOnlyToolsAndSpillTests`, `GuardrailAndProcessRunnerTests`, dan `OAuth21AndTokenRotationTests` (total suite: `567/567 lolos`).'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.0.0',
		version: 'v1.0.0',
		date: '2026-12-19',
		tests: '555/555',
		badges: ['public'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.0.0`,
		compareUrl: null,
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.0.0/SHA256SUMS.txt`,
		hasUpgradeBlock: false,
		summary: {
			en: 'Initial Public Open-Source Release (Apache 2.0)',
			id: 'Rilis Publik Open-Source Perdana (Apache 2.0)'
		},
		groups: [
			{
				category: 'added',
				items: [
					{
						lead: {
							en: 'Apache 2.0 open-source launch:',
							id: 'Peluncuran open-source Apache 2.0:'
						},
						text: {
							en: 'Initial public open-source release under Apache 2.0 (`v1.0.0`).',
							id: 'Rilis publik open-source perdana di bawah lisensi Apache 2.0 (`v1.0.0`).'
						}
					},
					{
						lead: {
							en: 'Dual-port local MCP & Admin daemon:',
							id: 'Daemon MCP & Admin lokal dual-port:'
						},
						text: {
							en: 'Isolated `:5100` (MCP + OAuth 2.1 + `/healthz`) and `:5101` (localhost-only embedded Admin Dashboard UI with CSRF nonce and strict CSP).',
							id: 'Terisolasi pada `:5100` (MCP + OAuth 2.1 + `/healthz`) dan `:5101` (Admin Dashboard UI tertanam khusus localhost dengan CSRF nonce dan CSP ketat).'
						}
					},
					{
						lead: {
							en: '5-Gate security pipeline:',
							id: 'Pipeline keamanan 5-Gate:'
						},
						text: {
							en: 'Gate 1 Auth & Validation, Gate 2 `WorkspacePathGuard` + `.git` lock + Hard Secret Denylist, Gate 3 Loop Breaker & Session Rules, Gate 4 Local Manual Approval via SSE, Gate 5 `AtomicEditEngine` + `ControlledProcessRunner` + Spill Cache + SQLite WAL Audit Log.',
							id: 'Gate 1 Autentikasi & Validasi, Gate 2 `WorkspacePathGuard` + kunci `.git` + Hard Secret Denylist, Gate 3 Loop Breaker & Aturan Sesi, Gate 4 Persetujuan Manual Lokal via SSE, Gate 5 `AtomicEditEngine` + `ControlledProcessRunner` + Spill Cache + Log Audit SQLite WAL.'
						}
					},
					{
						lead: {
							en: 'Cross-platform self-contained packaging:',
							id: 'Paket self-contained lintas platform:'
						},
						text: {
							en: 'Platform-split packaging (`win-x64` AV-clean unpacked bundle with native `WinExe` `haspraw.exe` + `EventWaitHandle` shutdown; `linux-x64`, `osx-arm64`, `osx-x64` single-file binaries) with SHA-256 verified installers and `haspra update`.',
							id: 'Paket terpisah per platform (`win-x64` bundle unpacked bebas AV dengan `WinExe` native `haspraw.exe` + shutdown `EventWaitHandle`; biner single-file `linux-x64`, `osx-arm64`, `osx-x64`) dilengkapi installer terverifikasi SHA-256 dan `haspra update`.'
						}
					},
					{
						lead: {
							en: 'Bilingual documentation & mobile Admin UI:',
							id: 'Dokumentasi dwibahasa & Admin UI mobile:'
						},
						text: {
							en: 'Bilingual documentation website (`EN` / `ID`) with SEO metadata, OG preview, and responsive mobile Admin UI.',
							id: 'Situs dokumentasi dwibahasa (`EN` / `ID`) dengan metadata SEO, pratinjau OG, serta Admin UI responsif untuk mobile.'
						}
					}
				]
			}
		]
	}
];

/**
 * Safely splits backtick-delimited inline code segments into structured tokens
 * so Svelte can render `<code class="inline-code">` without `{@html}`.
 */
export function parseInlineCode(rawText: string): InlineTextPart[] {
	const parts = rawText.split('`');
	if (parts.length <= 1) {
		return rawText ? [{ text: rawText, isCode: false }] : [];
	}

	const tokens: InlineTextPart[] = [];
	const hasUnmatchedTrailing = parts.length % 2 === 0;

	for (let i = 0; i < parts.length; i++) {
		const segment = parts[i];
		if (!segment) continue;
		const isTrailingLiteral = hasUnmatchedTrailing && i === parts.length - 1;
		const isCode = i % 2 === 1 && !isTrailingLiteral;
		tokens.push({
			text: isTrailingLiteral ? '`' + segment : segment,
			isCode
		});
	}

	return tokens;
}

export function countChangelogCategories(
	releases: readonly ChangelogRelease[]
): Record<ChangelogFilter, number> {
	const counts: Record<ChangelogFilter, number> = {
		all: 0,
		security: 0,
		fixed: 0,
		added: 0,
		changed: 0
	};

	for (const rel of releases) {
		for (const grp of rel.groups) {
			const count = grp.items.length;
			counts.all += count;
			counts[grp.category] += count;
		}
	}

	return counts;
}

export function itemMatchesQuery(item: ChangelogItem, normalizedQuery: string): boolean {
	if (!normalizedQuery) return true;
	const haystack = [
		item.lead.en,
		item.lead.id,
		item.text.en,
		item.text.id,
		...(item.subItems ? item.subItems.flatMap((sub) => [sub.en, sub.id]) : [])
	]
		.join(' ')
		.toLowerCase();
	return haystack.includes(normalizedQuery);
}

export function filterChangelogReleases(
	releases: readonly ChangelogRelease[],
	category: ChangelogFilter,
	rawQuery: string
): ChangelogRelease[] {
	const q = rawQuery.trim().toLowerCase();
	const filtered: ChangelogRelease[] = [];

	for (const rel of releases) {
		const releaseHit =
			q.length > 0 &&
			(rel.version.toLowerCase().includes(q) ||
				rel.date.toLowerCase().includes(q) ||
				rel.summary.en.toLowerCase().includes(q) ||
				rel.summary.id.toLowerCase().includes(q));

		const groups: ChangelogGroup[] = [];
		for (const grp of rel.groups) {
			if (category !== 'all' && grp.category !== category) continue;
			const items = grp.items.filter((item) => releaseHit || itemMatchesQuery(item, q));
			if (items.length > 0) {
				groups.push({ category: grp.category, items });
			}
		}

		if (groups.length > 0) {
			filtered.push({ ...rel, groups });
		}
	}

	return filtered;
}
