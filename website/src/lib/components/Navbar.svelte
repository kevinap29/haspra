<script lang="ts">
	import { goto } from '$app/navigation';
	import { page } from '$app/state';
	import { APP_VERSION, DEFAULT_DOC_SLUG, EXTERNAL_LINKS } from '#lib/constants.ts';
	import { I18N, type Lang } from '#lib/i18n.ts';
	import { changelogHref, demoHref, docHref, homeHref } from '#lib/paths.ts';
	import { appState } from '#lib/state.svelte.ts';
	import {
		BTN_DEFAULT,
		BTN_ICON,
		BTN_PRIMARY,
		BTN_SM,
		CONTAINER,
		KBD_BADGE,
		PILL_TEAL
	} from '#lib/ui/styles.ts';
	import BrandLogo from './BrandLogo.svelte';

	let activeSection = $derived.by<'home' | 'docs' | 'changelog' | 'demo'>(() => {
		const routeId = page.route.id ?? '/';
		if (routeId.startsWith('/changelog')) return 'changelog';
		if (routeId.startsWith('/demo')) return 'demo';
		if (routeId.startsWith('/docs') || routeId.startsWith('/[lang=lang]/docs')) {
			return 'docs';
		}
		return 'home';
	});

	let activeLang = $derived<Lang>(
		page.params.lang === 'en' || page.params.lang === 'id' ? page.params.lang : appState.lang
	);

	let t = $derived(I18N[activeLang]);

	let docsHref = $derived(docHref(activeLang, DEFAULT_DOC_SLUG));

	$effect(() => {
		// Close mobile menu drawer whenever route pathname changes
		void page.url.pathname;
		appState.mobileMenuOpen = false;
	});

	function handleWindowKeydown(e: KeyboardEvent) {
		if (e.key === 'Escape' && appState.mobileMenuOpen) {
			appState.mobileMenuOpen = false;
		}
	}

	async function switchLang(nextLang: Lang) {
		appState.setLang(nextLang);

		const routeLang = page.params.lang;
		if (routeLang === 'en' || routeLang === 'id') {
			const slug = page.params.slug ?? DEFAULT_DOC_SLUG;
			const headingId = page.url.hash.replace(/^#/, '') || null;
			await goto(docHref(nextLang, slug, headingId), { reset: false });
		}
	}

	const NAV_TAB_BASE =
		'rounded-md px-3 py-1.5 text-[13px] font-medium whitespace-nowrap transition-colors';
	const NAV_TAB_ACTIVE =
		'bg-teal-500/14 font-semibold text-teal-600 dark:text-teal-400';
	const NAV_TAB_IDLE =
		'text-slate-600 hover:bg-slate-100 hover:text-slate-900 dark:text-zinc-400 dark:hover:bg-obsidian-elevated dark:hover:text-zinc-100';

	const SEG_BTN_BASE =
		'cursor-pointer rounded px-2 py-1 text-[11px] font-semibold transition-colors';
	const SEG_BTN_ACTIVE = 'bg-teal-600 text-white';
	const SEG_BTN_IDLE =
		'bg-transparent text-slate-600 hover:text-slate-900 dark:text-zinc-400 dark:hover:text-zinc-100';
</script>

<svelte:window onkeydown={handleWindowKeydown} />

<header
	class="sticky top-0 z-40 h-[60px] border-b border-slate-200 bg-slate-50/88 backdrop-blur-md dark:border-zinc-800 dark:bg-obsidian-canvas/85"
>
	<div class="{CONTAINER} flex h-full items-center justify-between gap-2 sm:gap-4">
		<div class="flex min-w-0 items-center gap-3 sm:gap-5">
			<div class="flex min-w-0 items-center gap-2">
				<a
					href={homeHref()}
					class="flex shrink-0 items-center gap-2 text-[16px] font-bold tracking-[-0.02em] text-slate-900 dark:text-zinc-100"
					aria-label="Haspra Home"
				>
					<BrandLogo />
					<span>Haspra</span>
				</a>
				<a
					href={changelogHref()}
					class="{PILL_TEAL} hidden font-mono tabular-nums transition-colors hover:border-teal-400 hover:bg-teal-500/20 sm:inline-flex"
					aria-label={`Haspra Changelog ${APP_VERSION}`}
				>
					{APP_VERSION}
				</a>
			</div>

			<nav class="hidden items-center gap-1 lg:flex" aria-label="Primary Views">
				<a
					href={homeHref()}
					class="{NAV_TAB_BASE} {activeSection === 'home' ? NAV_TAB_ACTIVE : NAV_TAB_IDLE}"
					aria-current={activeSection === 'home' ? 'page' : undefined}
				>
					{t.navHome}
				</a>
				<a
					href={docsHref}
					class="{NAV_TAB_BASE} {activeSection === 'docs' ? NAV_TAB_ACTIVE : NAV_TAB_IDLE}"
					aria-current={activeSection === 'docs' ? 'page' : undefined}
				>
					{t.navDocs}
				</a>
				<a
					href={changelogHref()}
					class="{NAV_TAB_BASE} {activeSection === 'changelog' ? NAV_TAB_ACTIVE : NAV_TAB_IDLE}"
					aria-current={activeSection === 'changelog' ? 'page' : undefined}
				>
					{t.navChangelog}
				</a>
				<a
					href={demoHref()}
					class="{NAV_TAB_BASE} {activeSection === 'demo' ? NAV_TAB_ACTIVE : NAV_TAB_IDLE}"
					aria-current={activeSection === 'demo' ? 'page' : undefined}
				>
					{t.navDemo}
				</a>
			</nav>
		</div>

		<div class="flex shrink-0 items-center gap-1.5 sm:gap-2">
			<button
				type="button"
				class="inline-flex h-[34px] w-[34px] shrink-0 cursor-pointer items-center justify-center gap-2 rounded-md border border-slate-300 bg-white px-0 text-xs text-slate-500 transition-colors hover:border-slate-400 hover:text-slate-900 md:w-auto md:px-2.5 dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-400 dark:hover:border-zinc-500 dark:hover:text-zinc-100"
				aria-label="Search Documentation"
				onclick={() => (appState.searchOpen = true)}
			>
				<svg
					width="15"
					height="15"
					viewBox="0 0 24 24"
					fill="none"
					stroke="currentColor"
					stroke-width="2"
					stroke-linecap="round"
					stroke-linejoin="round"
					aria-hidden="true"
				>
					<circle cx="11" cy="11" r="7" />
					<path d="m20 20-3.5-3.5" />
				</svg>
				<span class="hidden md:inline">{t.searchBtn}</span>
				<span class="{KBD_BADGE} hidden md:inline-flex">Ctrl K</span>
			</button>

			<div
				class="inline-flex items-center rounded-md border border-slate-300 bg-white p-0.5 dark:border-zinc-700 dark:bg-obsidian-surface"
				role="group"
				aria-label="Language Switcher"
			>
				<button
					type="button"
					class="{SEG_BTN_BASE} {activeLang === 'en' ? SEG_BTN_ACTIVE : SEG_BTN_IDLE}"
					aria-pressed={activeLang === 'en'}
					onclick={() => switchLang('en')}
				>
					EN
				</button>
				<button
					type="button"
					class="{SEG_BTN_BASE} {activeLang === 'id' ? SEG_BTN_ACTIVE : SEG_BTN_IDLE}"
					aria-pressed={activeLang === 'id'}
					onclick={() => switchLang('id')}
				>
					ID
				</button>
			</div>

			<button
				type="button"
				class={BTN_ICON}
				aria-label="Toggle Dark or Light Theme"
				title="Toggle Theme"
				onclick={() => appState.toggleTheme()}
			>
				{#if appState.theme === 'dark'}
					<svg
						width="15"
						height="15"
						viewBox="0 0 24 24"
						fill="none"
						stroke="currentColor"
						stroke-width="2"
						stroke-linecap="round"
						stroke-linejoin="round"
						aria-hidden="true"
					>
						<circle cx="12" cy="12" r="4" />
						<path
							d="M12 2v2M12 20v2M4.93 4.93l1.41 1.41M17.66 17.66l1.41 1.41M2 12h2M20 12h2M6.34 17.66l-1.41 1.41M19.07 4.93l-1.41 1.41"
						/>
					</svg>
				{:else}
					<svg
						width="15"
						height="15"
						viewBox="0 0 24 24"
						fill="none"
						stroke="currentColor"
						stroke-width="2"
						stroke-linecap="round"
						stroke-linejoin="round"
						aria-hidden="true"
					>
						<path d="M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9Z" />
					</svg>
				{/if}
			</button>

			<a
				href={EXTERNAL_LINKS.github}
				target="_blank"
				rel="noopener noreferrer"
				class="{BTN_SM} hidden lg:inline-flex"
				aria-label="Haspra GitHub Repository"
			>
				<span>GitHub</span>
				<svg
					width="12"
					height="12"
					viewBox="0 0 24 24"
					fill="none"
					stroke="currentColor"
					stroke-width="2"
					stroke-linecap="round"
					stroke-linejoin="round"
					aria-hidden="true"
				>
					<path d="M7 17 17 7M7 7h10v10" />
				</svg>
			</a>

			<button
				type="button"
				class="{BTN_SM} hidden lg:inline-flex"
				aria-label="Support Haspra"
				onclick={() => (appState.supportOpen = true)}
			>
				<svg
					width="13"
					height="13"
					viewBox="0 0 24 24"
					fill="none"
					stroke="currentColor"
					stroke-width="2"
					stroke-linecap="round"
					stroke-linejoin="round"
					class="text-rose-500 dark:text-rose-400"
					aria-hidden="true"
				>
					<path
						d="M19 14c1.49-1.46 3-3.21 3-5.5A5.5 5.5 0 0 0 16.5 3c-1.76 0-3 .5-4.5 2-1.5-1.5-2.74-2-4.5-2A5.5 5.5 0 0 0 2 8.5c0 2.3 1.5 4.05 3 5.5l7 7Z"
					/>
				</svg>
				<span>{t.supportBtn}</span>
			</button>

			<button
				type="button"
				class="{BTN_ICON} lg:hidden"
				aria-label={appState.mobileMenuOpen ? 'Close Navigation Menu' : 'Open Navigation Menu'}
				aria-expanded={appState.mobileMenuOpen}
				onclick={() => (appState.mobileMenuOpen = !appState.mobileMenuOpen)}
			>
				{#if appState.mobileMenuOpen}
					<svg
						width="16"
						height="16"
						viewBox="0 0 24 24"
						fill="none"
						stroke="currentColor"
						stroke-width="2"
						stroke-linecap="round"
						stroke-linejoin="round"
						aria-hidden="true"
					>
						<path d="M18 6 6 18M6 6l12 12" />
					</svg>
				{:else}
					<svg
						width="16"
						height="16"
						viewBox="0 0 24 24"
						fill="none"
						stroke="currentColor"
						stroke-width="2"
						stroke-linecap="round"
						stroke-linejoin="round"
						aria-hidden="true"
					>
						<path d="M4 7h16M4 12h16M4 17h16" />
					</svg>
				{/if}
			</button>
		</div>
	</div>
</header>

{#if appState.mobileMenuOpen}
	<!-- svelte-ignore a11y_click_events_have_key_events -->
	<!-- svelte-ignore a11y_no_static_element_interactions -->
	<div
		class="fixed inset-x-0 top-[60px] bottom-0 z-39 bg-black/50 backdrop-blur-[2px] lg:hidden"
		onclick={(e) => {
			if (e.target === e.currentTarget) appState.mobileMenuOpen = false;
		}}
	>
		<div
			class="flex max-h-[calc(100dvh-60px)] flex-col gap-3.5 overflow-y-auto border-b border-slate-200 bg-slate-50 p-4 shadow-xl sm:p-5 dark:border-zinc-800 dark:bg-obsidian-canvas"
			role="dialog"
			aria-modal="true"
			aria-label="Mobile Navigation"
		>
			<div class="flex items-center justify-between gap-2">
				<a
					href={homeHref()}
					class="flex items-center gap-2 text-base font-bold tracking-[-0.02em] text-slate-900 dark:text-zinc-100"
					onclick={() => (appState.mobileMenuOpen = false)}
				>
					<BrandLogo />
					<span>Haspra</span>
				</a>
				<a
					href={changelogHref()}
					class="{PILL_TEAL} font-mono tabular-nums"
					aria-label={`Haspra Changelog ${APP_VERSION}`}
					onclick={() => (appState.mobileMenuOpen = false)}
				>
					{APP_VERSION}
				</a>
			</div>

			<div class="flex flex-col gap-2">
				<a
					href={homeHref()}
					class={activeSection === 'home' ? BTN_PRIMARY : BTN_DEFAULT}
					aria-current={activeSection === 'home' ? 'page' : undefined}
					onclick={() => (appState.mobileMenuOpen = false)}
				>
					{t.navHome}
				</a>
				<a
					href={docsHref}
					class={activeSection === 'docs' ? BTN_PRIMARY : BTN_DEFAULT}
					aria-current={activeSection === 'docs' ? 'page' : undefined}
					onclick={() => (appState.mobileMenuOpen = false)}
				>
					{t.navDocs}
				</a>
				<a
					href={changelogHref()}
					class={activeSection === 'changelog' ? BTN_PRIMARY : BTN_DEFAULT}
					aria-current={activeSection === 'changelog' ? 'page' : undefined}
					onclick={() => (appState.mobileMenuOpen = false)}
				>
					{t.navChangelog}
				</a>
				<a
					href={demoHref()}
					class={activeSection === 'demo' ? BTN_PRIMARY : BTN_DEFAULT}
					aria-current={activeSection === 'demo' ? 'page' : undefined}
					onclick={() => (appState.mobileMenuOpen = false)}
				>
					{t.navDemo}
				</a>
			</div>

			<hr class="w-full border-0 border-t border-slate-200 dark:border-zinc-800" />

			<div class="flex flex-wrap gap-2.5">
				<a
					href={EXTERNAL_LINKS.github}
					target="_blank"
					rel="noopener noreferrer"
					class="{BTN_DEFAULT} flex-1"
				>
					<span>GitHub</span>
					<svg
						width="12"
						height="12"
						viewBox="0 0 24 24"
						fill="none"
						stroke="currentColor"
						stroke-width="2"
						stroke-linecap="round"
						stroke-linejoin="round"
						aria-hidden="true"
					>
						<path d="M7 17 17 7M7 7h10v10" />
					</svg>
				</a>
				<button
					type="button"
					class="{BTN_DEFAULT} flex-1"
					onclick={() => {
						appState.mobileMenuOpen = false;
						appState.supportOpen = true;
					}}
				>
					<svg
						width="13"
						height="13"
						viewBox="0 0 24 24"
						fill="none"
						stroke="currentColor"
						stroke-width="2"
						stroke-linecap="round"
						stroke-linejoin="round"
						class="text-rose-500 dark:text-rose-400"
						aria-hidden="true"
					>
						<path
							d="M19 14c1.49-1.46 3-3.21 3-5.5A5.5 5.5 0 0 0 16.5 3c-1.76 0-3 .5-4.5 2-1.5-1.5-2.74-2-4.5-2A5.5 5.5 0 0 0 2 8.5c0 2.3 1.5 4.05 3 5.5l7 7Z"
						/>
					</svg>
					<span>{t.supportBtn}</span>
				</button>
			</div>
		</div>
	</div>
{/if}
