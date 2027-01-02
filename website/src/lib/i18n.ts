import { INSTALL_CMDS } from './constants';

export type Lang = 'en' | 'id';
export type Theme = 'dark' | 'light';
export type ToolCategory = 'all' | 'read' | 'write' | 'cli';

export interface UiStrings {
	pageTitleHome: string;
	pageTitleDemo: string;
	pageTitleChangelog: string;
	pageDescChangelog: string;
	navHome: string;
	navDocs: string;
	navChangelog: string;
	navDemo: string;
	searchBtn: string;
	supportBtn: string;
	heroEyebrow: string;
	heroTitlePre: string;
	heroTitleAccent: string;
	heroSub: string;
	shaPill: string;
	copyLabel: string;
	copiedToast: string;
	heroDemoCta: string;
	heroDocsCta: string;
	approveOnce: string;
	rejectBtn: string;
	resetPreview: string;
	statusPending: string;
	statusAllowed: string;
	statusRejected: string;
	archKicker: string;
	archTitle: string;
	archDesc: string;
	nodeClientBadge: string;
	nodeClientTitle: string;
	nodeClientDesc: string;
	nodePubBadge: string;
	nodePubTitle: string;
	archWallLabel: string;
	nodeAdminBadge: string;
	nodeAdminTitle: string;
	gatesKicker: string;
	gatesTitle: string;
	gatesDesc: string;
	toolsKicker: string;
	toolsTitle: string;
	toolsDesc: string;
	filterAll: string;
	filterRead: string;
	filterWrite: string;
	filterCli: string;
	qsKicker: string;
	qsTitle: string;
	qsDesc: string;
	supKicker: string;
	supTitle: string;
	supDesc: string;
	supGithubSponsors: string;
	supKofi: string;
	supTrakteer: string;
	docsMenuBtn: string;
	docsTocTitle: string;
	prevPage: string;
	nextPage: string;
	demoBadge: string;
	demoTitle: string;
	demoDesc: string;
	demoFullscreen: string;
	demoFallback: string;
	footerTagline: string;
	searchPlaceholder: string;
	searchEmpty: string;
	supportModalTitle: string;
	supportModalDesc: string;
	changelogKicker: string;
	changelogTitlePre: string;
	changelogTitleAccent: string;
	changelogSub: string;
	changelogGithubReleases: string;
	changelogTestsPassing: string;
	changelogSearchPlaceholder: string;
	changelogFilterAll: string;
	changelogCatSecurity: string;
	changelogCatFixed: string;
	changelogCatAdded: string;
	changelogCatChanged: string;
	changelogBadgeLatest: string;
	changelogBadgeSecurity: string;
	changelogBadgePublic: string;
	changelogTestsLabel: string;
	changelogReleaseLink: string;
	changelogComparePrefix: string;
	changelogShaLink: string;
	changelogUpgradeTitle: string;
	changelogUpgradeCmdNote: string;
	changelogUpgradePlatformNote: string;
	changelogUpgradeShaNote: string;
	changelogEmptyTitle: string;
	changelogEmptyDesc: string;
	changelogResetFilters: string;
	changelogReleasesTitle: string;
	changelogJumpLabel: string;
	changelogOlderReleases: string;
	changelogShowFewer: string;
	changelogVersionSearchPlaceholder: string;
}

export const I18N: Record<Lang, UiStrings> = {
	en: {
		pageTitleHome: 'Haspra — Secure Local Workspace MCP Daemon & Documentation',
		pageTitleDemo: 'Live Interactive Demo — Haspra Admin Console (:5101)',
		pageTitleChangelog: 'Changelog — Haspra Releases & Security Updates',
		pageDescChangelog:
			'Semantic Versioning releases, security hardening patches, and cross-platform packaging updates for the Haspra local workspace MCP daemon.',
		navHome: 'Home',
		navDocs: 'Docs',
		navChangelog: 'Changelog',
		navDemo: 'Live Demo',
		searchBtn: 'Search',
		supportBtn: 'Support',
		heroEyebrow: 'Open Source · Apache-2.0 · .NET 10 Self-Contained',
		heroTitlePre: 'Connect Cloud AI to Local Repos — ',
		heroTitleAccent: 'Under Your Lock & Key.',
		heroSub:
			'Haspra is a self-contained .NET 10 local workspace MCP daemon linking Gemini Web (OAuth 2.1), CLI, Cursor, Claude, and Antigravity via Streamable HTTP or --stdio — with 5 security gates, local diff approval, Built-In SDLC Pack, and Token Savings telemetry.',
		shaPill: 'SHA-256 Verified',
		copyLabel: 'Copy',
		copiedToast: 'Copied to clipboard!',
		heroDemoCta: 'Try Live Demo',
		heroDocsCta: 'Read Documentation',
		approveOnce: 'Approve Once',
		rejectBtn: 'Reject',
		resetPreview: 'Reset Preview',
		statusPending: 'PENDING · 72s',
		statusAllowed: 'ALLOWED · APPLIED',
		statusRejected: 'REJECTED · BLOCKED',
		archKicker: 'Dual-Port Kestrel Isolation',
		archTitle: 'Public MCP Tunnel Never Touches Local Admin Controls',
		archDesc:
			'Port :5100 exposes only strict MCP & OAuth 2.1 endpoints through your HTTPS tunnel. Port :5101 is bound exclusively to 127.0.0.1 with zero CORS and a per-boot CSRF nonce.',
		nodeClientBadge: 'Cloud AI & IDE Clients',
		nodeClientTitle: 'Gemini Web / CLI / IDE',
		nodeClientDesc: 'Connects over HTTPS using OAuth 2.1 + PKCE or Static Bearer PAT.',
		nodePubBadge: 'Public Surface',
		nodePubTitle: 'Public MCP & OAuth 2.1',
		archWallLabel: 'Localhost-Only Isolation Wall',
		nodeAdminBadge: 'Loopback Only',
		nodeAdminTitle: 'Embedded Admin Console',
		gatesKicker: 'Defense in Depth',
		gatesTitle: '5 Security Gates Before Anything Runs',
		gatesDesc:
			'Every MCP tool invocation passes five sequential verification gates before touching disk or spawning a subprocess.',
		toolsKicker: 'Model Context Protocol',
		toolsTitle: '8 Purpose-Built Workspace Tools',
		toolsDesc:
			'Fast read-only inspection, atomic diff patching, and sandboxed build/test checks — with JSON Schema 2020-12 constraints, typed outputSchema & StructuredContent, and zero arbitrary shell escape.',
		filterAll: 'All (8)',
		filterRead: 'Read-Only (6)',
		filterWrite: 'Write (1)',
		filterCli: 'CLI (1)',
		qsKicker: '3-Command Quick Start',
		qsTitle: 'Up and Running in Under 2 Minutes',
		qsDesc:
			'Zero .NET runtime required. Packaged as native WinExe on Windows (no console flash) and single-file binaries on Linux & macOS.',
		supKicker: 'Apache 2.0 License · 100% Free & Open Source',
		supTitle: 'Support Independent Security Tooling',
		supDesc:
			'Haspra is free forever under the Apache 2.0 License. Community donations directly fund official Windows Code Signing certificates, Apple Developer Notarization, and ongoing cross-OS maintenance.',
		supGithubSponsors: 'GitHub Sponsors (Monthly / One-Time)',
		supKofi: 'Ko-fi (Global — PayPal / Cards)',
		supTrakteer: 'Trakteer (Indonesia — QRIS / GoPay / OVO / DANA)',
		docsMenuBtn: 'Documentation Menu',
		docsTocTitle: 'On This Page',
		prevPage: '← Previous',
		nextPage: 'Next →',
		demoBadge: 'Interactive Simulator',
		demoTitle: 'Haspra Admin Console (:5101) — Live Interactive Demo',
		demoDesc:
			'Test all 8 simulator scenarios, unified diff approvals, loop breaker triggers, and Windows/POSIX OS toggles directly in your browser.',
		demoFullscreen: 'Open Fullscreen in New Tab ↗',
		demoFallback:
			'Prefer a distraction-free console view? Open the standalone simulator fullscreen in a new tab.',
		footerTagline: 'Apache 2.0 License · Local Workspace MCP Daemon',
		searchPlaceholder: 'Search Haspra docs (e.g., OAuth, Gate 2, systemd, update)...',
		searchEmpty: 'No matching documentation sections found.',
		supportModalTitle: '♡ Support Haspra',
		supportModalDesc:
			'Haspra is 100% free & Apache-2.0 open-source. Donations directly help cover Windows Code Signing certificates, Apple Developer Notarization, and continuous maintenance.',
		changelogKicker: 'RELEASE HISTORY',
		changelogTitlePre: 'Haspra',
		changelogTitleAccent: 'Changelog',
		changelogSub:
			'Semantic Versioning releases, security hardening patches, and cross-platform packaging updates for the local workspace MCP daemon.',
		changelogGithubReleases: 'GitHub Releases',
		changelogTestsPassing: '706/706 Tests Passing',
		changelogSearchPlaceholder: 'Filter (ReDoS, Git, OAuth, UTF-8)...',
		changelogFilterAll: 'All',
		changelogCatSecurity: 'Security',
		changelogCatFixed: 'Fixed',
		changelogCatAdded: 'Added',
		changelogCatChanged: 'Changed',
		changelogBadgeLatest: 'Latest',
		changelogBadgeSecurity: 'Security Patch',
		changelogBadgePublic: 'Public Release',
		changelogTestsLabel: 'tests',
		changelogReleaseLink: 'GitHub Release ↗',
		changelogComparePrefix: 'Compare',
		changelogShaLink: 'SHA256SUMS.txt ↗',
		changelogUpgradeTitle: 'Upgrade & Verification',
		changelogUpgradeCmdNote: 'Run the built-in self-updater on any installed platform:',
		changelogUpgradePlatformNote:
			'Packaging split: Windows (win-x64) ships as an AV-clean unpacked multi-file bundle (haspra.exe + native WinExe haspraw.exe); Linux & macOS ship as single-file binaries.',
		changelogUpgradeShaNote:
			'All release artifacts and installers verify cryptographic SHA-256 digests against SHA256SUMS.txt before replacing binaries.',
		changelogEmptyTitle: 'No matching changelog entries',
		changelogEmptyDesc: 'Try clearing your keyword search or switching back to All categories.',
		changelogResetFilters: 'Reset Filters',
		changelogReleasesTitle: 'Releases',
		changelogJumpLabel: 'Version',
		changelogOlderReleases: 'Older releases',
		changelogShowFewer: 'Show fewer',
		changelogVersionSearchPlaceholder: 'Find version...'
	},
	id: {
		pageTitleHome: 'Haspra — Daemon MCP Workspace Lokal & Dokumentasi',
		pageTitleDemo: 'Demo Interaktif — Konsol Admin Haspra (:5101)',
		pageTitleChangelog: 'Catatan Perubahan — Rilis & Pembaruan Keamanan Haspra',
		pageDescChangelog:
			'Rilis Semantic Versioning, patch penguatan keamanan, serta pembaruan paket lintas platform untuk daemon MCP workspace lokal Haspra.',
		navHome: 'Beranda',
		navDocs: 'Dokumentasi',
		navChangelog: 'Changelog',
		navDemo: 'Demo Interaktif',
		searchBtn: 'Cari',
		supportBtn: 'Dukung',
		heroEyebrow: 'Open Source · Apache-2.0 · .NET 10 Self-Contained',
		heroTitlePre: 'Hubungkan Cloud AI ke Repo Lokal — ',
		heroTitleAccent: 'Sepenuhnya di Bawah Kendalimu.',
		heroSub:
			'Haspra adalah daemon MCP workspace lokal .NET 10 self-contained yang menghubungkan Gemini Web (OAuth 2.1), CLI, Cursor, Claude, dan Antigravity lewat Streamable HTTP atau --stdio — lengkap dengan 5 gerbang keamanan, approval diff lokal, Built-In SDLC Pack, dan telemetri Token Savings.',
		shaPill: 'Terverifikasi SHA-256',
		copyLabel: 'Salin',
		copiedToast: 'Berhasil disalin!',
		heroDemoCta: 'Coba Demo Interaktif',
		heroDocsCta: 'Baca Dokumentasi',
		approveOnce: 'Izinkan Sekali',
		rejectBtn: 'Tolak',
		resetPreview: 'Reset Pratinjau',
		statusPending: 'MENUNGGU · 72d',
		statusAllowed: 'DIIZINKAN · DITERAPKAN',
		statusRejected: 'DITOLAK · DIBLOKIR',
		archKicker: 'Isolasi Dual-Port Kestrel',
		archTitle: 'Tunnel Publik Tidak Pernah Menyentuh Kontrol Admin Lokal',
		archDesc:
			'Port :5100 hanya membuka endpoint MCP & OAuth 2.1 melalui HTTPS tunnel. Port :5101 terikat eksklusif ke 127.0.0.1 tanpa CORS dan memakai nonce CSRF per-boot.',
		nodeClientBadge: 'Klien Cloud AI & IDE',
		nodeClientTitle: 'Gemini Web / CLI / IDE',
		nodeClientDesc: 'Terhubung melalui HTTPS memakai OAuth 2.1 + PKCE atau Static Bearer PAT.',
		nodePubBadge: 'Permukaan Publik',
		nodePubTitle: 'MCP Publik & OAuth 2.1',
		archWallLabel: 'Dinding Isolasi Localhost-Only',
		nodeAdminBadge: 'Khusus Loopback',
		nodeAdminTitle: 'Konsol Admin Tertanam',
		gatesKicker: 'Pertahanan Berlapis',
		gatesTitle: '5 Gerbang Keamanan Sebelum Eksekusi',
		gatesDesc:
			'Setiap pemanggilan tool MCP melewati lima gerbang verifikasi berurutan sebelum menyentuh disk atau menjalankan subproses.',
		toolsKicker: 'Model Context Protocol',
		toolsTitle: '8 Tool Workspace Terstruktur',
		toolsDesc:
			'Inspeksi read-only cepat, patch diff atomik, serta build/test terisolasi — dengan constraint JSON Schema 2020-12, outputSchema bertipe & StructuredContent, tanpa akses shell bebas.',
		filterAll: 'Semua (8)',
		filterRead: 'Read-Only (6)',
		filterWrite: 'Write (1)',
		filterCli: 'CLI (1)',
		qsKicker: 'Quick Start 3 Perintah',
		qsTitle: 'Siap Jalan Kurang dari 2 Menit',
		qsDesc:
			'Tanpa perlu .NET Runtime. Dikemas sebagai WinExe native di Windows (tanpa kedipan konsol) dan binary single-file di Linux & macOS.',
		supKicker: 'Lisensi Apache 2.0 · 100% Gratis & Open Source',
		supTitle: 'Dukung Pengembangan Tooling Keamanan Lokal',
		supDesc:
			'Haspra gratis selamanya dengan lisensi Apache 2.0. Donasi komunitas langsung membantu biaya sertifikat Windows Code Signing, Apple Developer Notarization, dan pemeliharaan lintas OS.',
		supGithubSponsors: 'GitHub Sponsors (Bulanan / Sekali)',
		supKofi: 'Ko-fi (Global — PayPal / Kartu)',
		supTrakteer: 'Trakteer (Indonesia — QRIS / GoPay / OVO / DANA)',
		docsMenuBtn: 'Menu Dokumentasi',
		docsTocTitle: 'Di Halaman Ini',
		prevPage: '← Sebelumnya',
		nextPage: 'Berikutnya →',
		demoBadge: 'Simulator Interaktif',
		demoTitle: 'Konsol Admin Haspra (:5101) — Demo Interaktif',
		demoDesc:
			'Uji 8 skenario simulator, approval unified diff, pemicu loop breaker, dan toggle OS Windows/POSIX langsung di browser.',
		demoFullscreen: 'Buka Layar Penuh di Tab Baru ↗',
		demoFallback:
			'Ingin tampilan konsol penuh tanpa gangguan? Buka simulator mandiri di tab baru.',
		footerTagline: 'Lisensi Apache 2.0 · Daemon MCP Workspace Lokal',
		searchPlaceholder: 'Cari dokumentasi Haspra (mis. OAuth, Gate 2, systemd, update)...',
		searchEmpty: 'Tidak ada bagian dokumentasi yang cocok.',
		supportModalTitle: '♡ Dukung Haspra',
		supportModalDesc:
			'Haspra 100% gratis & open-source Apache-2.0. Donasi membantu biaya sertifikat Windows Code Signing, Apple Developer Notarization, dan pemeliharaan rutin.',
		changelogKicker: 'RIWAYAT RILIS',
		changelogTitlePre: 'Catatan Perubahan',
		changelogTitleAccent: 'Haspra',
		changelogSub:
			'Rilis Semantic Versioning, patch penguatan keamanan, serta pembaruan paket lintas platform untuk daemon MCP workspace lokal.',
		changelogGithubReleases: 'Rilis GitHub',
		changelogTestsPassing: '706/706 Tes Lolos',
		changelogSearchPlaceholder: 'Filter (ReDoS, Git, OAuth, UTF-8)...',
		changelogFilterAll: 'Semua',
		changelogCatSecurity: 'Keamanan',
		changelogCatFixed: 'Perbaikan',
		changelogCatAdded: 'Ditambahkan',
		changelogCatChanged: 'Diubah',
		changelogBadgeLatest: 'Terbaru',
		changelogBadgeSecurity: 'Patch Keamanan',
		changelogBadgePublic: 'Rilis Publik',
		changelogTestsLabel: 'tes',
		changelogReleaseLink: 'Rilis GitHub ↗',
		changelogComparePrefix: 'Bandingkan',
		changelogShaLink: 'SHA256SUMS.txt ↗',
		changelogUpgradeTitle: 'Upgrade & Verifikasi',
		changelogUpgradeCmdNote: 'Jalankan pembaruan otomatis bawaan di platform mana pun:',
		changelogUpgradePlatformNote:
			'Pemisahan paket: Windows (win-x64) dirilis sebagai bundle multi-file unpacked bebas AV (haspra.exe + WinExe haspraw.exe); Linux & macOS dirilis sebagai biner single-file.',
		changelogUpgradeShaNote:
			'Semua artefak rilis dan skrip instalasi memverifikasi digest kriptografis SHA-256 terhadap SHA256SUMS.txt sebelum mengganti biner.',
		changelogEmptyTitle: 'Tidak ada catatan perubahan yang cocok',
		changelogEmptyDesc: 'Coba hapus kata kunci pencarian atau kembalikan filter ke Semua kategori.',
		changelogResetFilters: 'Reset Filter',
		changelogReleasesTitle: 'Daftar Rilis',
		changelogJumpLabel: 'Versi',
		changelogOlderReleases: 'Rilis lebih lama',
		changelogShowFewer: 'Tampilkan lebih sedikit',
		changelogVersionSearchPlaceholder: 'Cari versi...'
	}
};

export interface GateItem {
	span: 'gate-span-2' | 'gate-span-3';
	badge: string;
	tone: 'pill-teal' | 'pill-rose' | 'pill-amber' | 'pill-sky' | 'pill-emerald';
	title: Record<Lang, string>;
	text: Record<Lang, string>;
}

export const GATES_DATA: GateItem[] = [
	{
		span: 'gate-span-2',
		badge: 'GATE 1',
		tone: 'pill-teal',
		title: { en: 'Dual-Auth & Kill Switch', id: 'Dual-Auth & Saklar Darurat' },
		text: {
			en: 'Constant-time FixedTimeEquals verification for OAuth 2.1 (haspra_at_*) & Static PAT (haspra_live_*), IP rate-limiting (429), plus instant global Pause All Calls kill switch.',
			id: 'Verifikasi FixedTimeEquals untuk OAuth 2.1 (haspra_at_*) & Static PAT (haspra_live_*), rate-limit IP (429), serta saklar Pause All Calls seketika.'
		}
	},
	{
		span: 'gate-span-2',
		badge: 'GATE 2 · NON-OVERRIDABLE',
		tone: 'pill-rose',
		title: { en: 'Path, Symlink & Secret Guard', id: 'Penjaga Path, Symlink & Rahasia' },
		text: {
			en: 'Canonical boundary validation blocking symlinks, Windows ADS & 8.3 short paths, absolute .git/** lock, Hard Secret Denylist, nested .gitignore, and native C# BuiltInSdlcGuardrailEvaluator (zero Node.js) or optional custom sdlc-guardrails.mjs.',
			id: 'Validasi batas path kanonikal yang memblokir symlink, Windows ADS & 8.3, kunci absolut .git/**, Hard Secret Denylist, .gitignore bertingkat, serta BuiltInSdlcGuardrailEvaluator C# native (tanpa Node.js) atau sdlc-guardrails.mjs kustom opsional.'
		}
	},
	{
		span: 'gate-span-2',
		badge: 'GATE 3',
		tone: 'pill-amber',
		title: { en: 'Policy & Loop Breaker', id: 'Kebijakan & Pemutus Loop' },
		text: {
			en: 'Per-workspace policy (AskApprove / ReadOnly), AutoApproveOverride (FollowGlobal / AlwaysAsk / Safe), in-memory Session Rules, and Loop Breaker (>10 mutations/60s or 3 consecutive failures).',
			id: 'Kebijakan per-workspace (AskApprove / ReadOnly), AutoApproveOverride, Session Rules di memori, dan Loop Breaker (>10 mutasi/60d atau 3 kegagalan beruntun).'
		}
	},
	{
		span: 'gate-span-3',
		badge: 'GATE 4',
		tone: 'pill-sky',
		title: { en: 'Local Approval Queue & Unified Diff', id: 'Antrean Approval Lokal & Unified Diff' },
		text: {
			en: 'Every write or CLI check pauses in the :5101 console with unified diff preview, SHA-256 pre-check, delete warnings, 75s fail-closed countdown (120s for OAuth consent), and 10s MCP progress heartbeats.',
			id: 'Setiap penulisan atau cek CLI berhenti di konsol :5101 dengan pratinjau unified diff, pra-cek SHA-256, peringatan hapus, hitung mundur 75 detik fail-closed (120d untuk OAuth), dan heartbeat MCP tiap 10d.'
		}
	},
	{
		span: 'gate-span-3',
		badge: 'GATE 5',
		tone: 'pill-emerald',
		title: {
			en: 'Atomic Execution, Redaction & WAL Audit',
			id: 'Eksekusi Atomik, Redaksi & Audit WAL'
		},
		text: {
			en: 'TOCTOU-checked atomic writes with rollback, direct-ArgumentList subprocesses (WindowsJobObject / POSIX Force-Stop), Output Redactor, 8.8 KB spill cache, and SQLite WAL audit with NDJSON export.',
			id: 'Penulisan atomik anti-TOCTOU dengan rollback, subproses direct-ArgumentList (WindowsJobObject / Force-Stop POSIX), Output Redactor, cache spill 8,8 KB, dan audit SQLite WAL dengan ekspor NDJSON.'
		}
	}
];

export interface ToolItem {
	name: string;
	cat: Exclude<ToolCategory, 'all'>;
	badge: string;
	tone: 'pill-emerald' | 'pill-amber' | 'pill-rose';
	desc: Record<Lang, string>;
}

export const TOOLS_DATA: ToolItem[] = [
	{
		name: 'list_workspaces',
		cat: 'read',
		badge: 'READ-ONLY',
		tone: 'pill-emerald',
		desc: {
			en: 'List registered local repositories, policies, and active SDLC bundle status.',
			id: 'Menampilkan daftar repositori lokal terdaftar, kebijakan, dan status bundel SDLC.'
		}
	},
	{
		name: 'batch_search',
		cat: 'read',
		badge: 'READ-ONLY',
		tone: 'pill-emerald',
		desc: {
			en: 'Parallel text, regex, and glob file search honoring .gitignore & secret denylist.',
			id: 'Pencarian teks, regex, dan glob paralel yang mematuhi .gitignore & daftar blokir rahasia.'
		}
	},
	{
		name: 'quick_outline',
		cat: 'read',
		badge: 'READ-ONLY',
		tone: 'pill-emerald',
		desc: {
			en: 'Extract symbol outlines and structural headings across source files fast.',
			id: 'Mengekstrak kerangka simbol dan struktur kode di berbagai file secara cepat.'
		}
	},
	{
		name: 'read_slices',
		cat: 'read',
		badge: 'READ-ONLY',
		tone: 'pill-emerald',
		desc: {
			en: 'Read bounded line ranges with SHA-256 etags and 8.8 KB spill protection.',
			id: 'Membaca rentang baris terbatas dengan etag SHA-256 dan proteksi spill 8,8 KB.'
		}
	},
	{
		name: 'git_status_diff',
		cat: 'read',
		badge: 'READ-ONLY',
		tone: 'pill-emerald',
		desc: {
			en: 'Inspect working tree status, branch, and diffs safely without .git write access.',
			id: 'Memeriksa status working tree, branch, dan diff secara aman tanpa akses tulis .git.'
		}
	},
	{
		name: 'load_sdlc_context',
		cat: 'read',
		badge: 'READ-ONLY',
		tone: 'pill-emerald',
		desc: {
			en: 'Discover available local SDLC artifacts (catalog) or load on-demand agent, rule, and skill markdown.',
			id: 'Menemukan daftar artefak SDLC lokal (catalog) atau memuat markdown agent, rule, dan skill secara on-demand.'
		}
	},
	{
		name: 'apply_edits',
		cat: 'write',
		badge: 'WRITE · GATE 4',
		tone: 'pill-amber',
		desc: {
			en: 'Atomic multi-hunk file edits & creations protected by SHA-256 TOCTOU & diff approval.',
			id: 'Edit & pembuatan file multi-hunk atomik dengan proteksi SHA-256 TOCTOU & approval diff.'
		}
	},
	{
		name: 'run_checks',
		cat: 'cli',
		badge: 'CLI · SANDBOX',
		tone: 'pill-rose',
		desc: {
			en: 'Execute allowlisted build/test commands via direct ArgumentList with Force-Stop.',
			id: 'Menjalankan perintah build/test terdaftar lewat ArgumentList langsung dengan Force-Stop.'
		}
	}
];

export interface QuickStartCommand {
	label: Record<Lang, string>;
	cmd: string;
}

export interface QuickStartStep {
	num: string;
	fullWidth: boolean;
	title: Record<Lang, string>;
	commands: QuickStartCommand[];
	note: Record<Lang, string>;
}

export const QUICKSTART_STEPS: QuickStartStep[] = [
	{
		num: '1',
		fullWidth: true,
		title: { en: 'Install (SHA-256 Verified)', id: 'Instal (Terverifikasi SHA-256)' },
		commands: [
			{
				label: { en: 'Windows (PowerShell)', id: 'Windows (PowerShell)' },
				cmd: INSTALL_CMDS.win
			},
			{
				label: { en: 'Linux / macOS (Bash)', id: 'Linux / macOS (Bash)' },
				cmd: INSTALL_CMDS.unix
			},
			{
				label: { en: 'Docker (GHCR --stdio)', id: 'Docker (GHCR --stdio)' },
				cmd: INSTALL_CMDS.docker
			},
			{
				label: { en: 'Local CLI --stdio', id: 'CLI Lokal --stdio' },
				cmd: INSTALL_CMDS.stdio
			}
		],
		note: {
			en: 'Zero .NET runtime required. Native installers verify SHA256SUMS.txt automatically, add Haspra to PATH, and run xattr + ad-hoc codesign on macOS — or run the official GHCR OCI image directly.',
			id: 'Tanpa perlu .NET Runtime. Installer native otomatis memverifikasi SHA256SUMS.txt, menambahkan Haspra ke PATH, serta menjalankan xattr + ad-hoc codesign di macOS — atau jalankan langsung image OCI GHCR resmi.'
		}
	},
	{
		num: '2',
		fullWidth: false,
		title: { en: 'Interactive Setup Wizard', id: 'Wizard Konfigurasi Interaktif' },
		commands: [
			{
				label: { en: 'All Platforms', id: 'Semua Platform' },
				cmd: 'haspra setup'
			}
		],
		note: {
			en: 'Sets PublicMcpUrl, detects ~/.cloudflared, adds workspace, and prints OAuth & PAT credentials once.',
			id: 'Mengatur PublicMcpUrl, deteksi ~/.cloudflared, workspace awal, serta mencetak kredensial OAuth & PAT sekali.'
		}
	},
	{
		num: '3',
		fullWidth: false,
		title: { en: 'Install Background Service', id: 'Pasang Layanan Latar Belakang' },
		commands: [
			{
				label: { en: 'Install Service & Verify', id: 'Pasang Layanan & Verifikasi' },
				cmd: 'haspra service install && haspra doctor'
			}
		],
		note: {
			en: 'Windows uses native WinExe haspraw.exe; Linux uses systemd; macOS uses launchd. Optionally sync built-in SDLC agents to local IDEs via haspra clients sync --targets detected --dry-run.',
			id: 'Windows memakai WinExe native haspraw.exe; Linux memakai systemd; macOS memakai launchd. Opsional sinkronkan agen SDLC bawaan ke IDE lokal lewat haspra clients sync --targets detected --dry-run.'
		}
	}
];
