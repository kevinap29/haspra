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
		id: 'v1.0.1',
		version: 'v1.0.1',
		date: '2026-12-20',
		tests: '567/567',
		badges: ['latest', 'security'],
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
