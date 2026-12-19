<script lang="ts">
	import { goto } from '$app/navigation';
	import { base } from '$app/paths';
	import { page } from '$app/state';
	import { APP_VERSION, DEFAULT_DOC_SLUG, EXTERNAL_LINKS } from '$lib/constants';
	import { I18N, type Lang } from '$lib/i18n';
	import { appState } from '$lib/state.svelte';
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

	let docsHref = $derived(`${base}/${activeLang}/docs/${DEFAULT_DOC_SLUG}/`);

	$effect(() => {
		// Close mobile menu drawer whenever route pathname changes
		void page.url.pathname;
		appState.mobileMenuOpen = false;
	});

	async function switchLang(nextLang: Lang) {
		appState.setLang(nextLang);

		const routeLang = page.params.lang;
		if (routeLang === 'en' || routeLang === 'id') {
			const slug = page.params.slug ?? DEFAULT_DOC_SLUG;
			const hash = page.url.hash ?? '';
			await goto(`${base}/${nextLang}/docs/${slug}/${hash}`, { keepFocus: true });
		}
	}
</script>

<header class="navbar">
	<div class="container navbar-inner">
		<div class="nav-left">
			<div class="brand-group">
				<a href="{base}/" class="brand-link" aria-label="Haspra Home">
					<BrandLogo />
					<span>Haspra</span>
				</a>
				<a
					href="{base}/changelog/"
					class="pill pill-teal mono nav-version-pill"
					aria-label={`Haspra Changelog ${APP_VERSION}`}
				>
					{APP_VERSION}
				</a>
			</div>

			<nav class="nav-tabs" aria-label="Primary Views">
				<a
					href="{base}/"
					class={['nav-tab', { active: activeSection === 'home' }]}
					aria-current={activeSection === 'home' ? 'page' : undefined}
				>
					{t.navHome}
				</a>
				<a
					href={docsHref}
					class={['nav-tab', { active: activeSection === 'docs' }]}
					aria-current={activeSection === 'docs' ? 'page' : undefined}
				>
					{t.navDocs}
				</a>
				<a
					href="{base}/changelog/"
					class={['nav-tab', { active: activeSection === 'changelog' }]}
					aria-current={activeSection === 'changelog' ? 'page' : undefined}
				>
					{t.navChangelog}
				</a>
				<a
					href="{base}/demo/"
					class={['nav-tab', { active: activeSection === 'demo' }]}
					aria-current={activeSection === 'demo' ? 'page' : undefined}
				>
					{t.navDemo}
				</a>
			</nav>
		</div>

		<div class="nav-right">
			<button
				type="button"
				class="search-trigger"
				aria-label="Search Documentation"
				onclick={() => (appState.searchOpen = true)}
			>
				<svg
					class="search-trigger-icon"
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
				<span class="search-trigger-label">{t.searchBtn}</span>
				<span class="kbd search-kbd">Ctrl K</span>
			</button>

			<div class="segmented" role="group" aria-label="Language Switcher">
				<button
					type="button"
					class={{ active: activeLang === 'en' }}
					aria-pressed={activeLang === 'en'}
					onclick={() => switchLang('en')}
				>
					EN
				</button>
				<button
					type="button"
					class={{ active: activeLang === 'id' }}
					aria-pressed={activeLang === 'id'}
					onclick={() => switchLang('id')}
				>
					ID
				</button>
			</div>

			<button
				type="button"
				class="btn btn-icon"
				aria-label="Toggle Dark or Light Theme"
				title="Toggle Theme"
				onclick={() => appState.toggleTheme()}
			>
				<span aria-hidden="true">{appState.theme === 'dark' ? '☀' : '☾'}</span>
			</button>

			<a
				href={EXTERNAL_LINKS.github}
				target="_blank"
				rel="noopener noreferrer"
				class="btn btn-sm nav-desktop-only"
				aria-label="Haspra GitHub Repository"
			>
				GitHub ↗
			</a>

			<button
				type="button"
				class="btn btn-sm nav-desktop-only"
				aria-label="Support Haspra"
				onclick={() => (appState.supportOpen = true)}
			>
				♡ <span>{t.supportBtn}</span>
			</button>

			<button
				type="button"
				class="btn btn-icon mobile-menu-btn"
				aria-label="Open Navigation Menu"
				aria-expanded={appState.mobileMenuOpen}
				onclick={() => (appState.mobileMenuOpen = !appState.mobileMenuOpen)}
			>
				{appState.mobileMenuOpen ? '✕' : '☰'}
			</button>
		</div>
	</div>
</header>

{#if appState.mobileMenuOpen}
	<div class="mobile-drawer" role="dialog" aria-label="Mobile Navigation">
		<div class="mobile-drawer-head">
			<a href="{base}/" class="brand-link" onclick={() => (appState.mobileMenuOpen = false)}>
				<BrandLogo />
				<span>Haspra</span>
			</a>
			<a
				href="{base}/changelog/"
				class="pill pill-teal mono version-pill-link"
				aria-label={`Haspra Changelog ${APP_VERSION}`}
				onclick={() => (appState.mobileMenuOpen = false)}
			>
				{APP_VERSION}
			</a>
		</div>
		<div style="display:flex; flex-direction:column; gap:8px;">
			<a
				href="{base}/"
				class={['btn', { 'btn-primary': activeSection === 'home' }]}
				aria-current={activeSection === 'home' ? 'page' : undefined}
				onclick={() => (appState.mobileMenuOpen = false)}
			>
				{t.navHome}
			</a>
			<a
				href={docsHref}
				class={['btn', { 'btn-primary': activeSection === 'docs' }]}
				aria-current={activeSection === 'docs' ? 'page' : undefined}
				onclick={() => (appState.mobileMenuOpen = false)}
			>
				{t.navDocs}
			</a>
			<a
				href="{base}/changelog/"
				class={['btn', { 'btn-primary': activeSection === 'changelog' }]}
				aria-current={activeSection === 'changelog' ? 'page' : undefined}
				onclick={() => (appState.mobileMenuOpen = false)}
			>
				{t.navChangelog}
			</a>
			<a
				href="{base}/demo/"
				class={['btn', { 'btn-primary': activeSection === 'demo' }]}
				aria-current={activeSection === 'demo' ? 'page' : undefined}
				onclick={() => (appState.mobileMenuOpen = false)}
			>
				{t.navDemo}
			</a>
		</div>
		<hr style="border:none; border-top:1px solid var(--border); width:100%;" />
		<div style="display:flex; gap:10px; flex-wrap:wrap;">
			<a
				href={EXTERNAL_LINKS.github}
				target="_blank"
				rel="noopener noreferrer"
				class="btn"
				style="flex:1;"
			>
				GitHub ↗
			</a>
			<button
				type="button"
				class="btn"
				style="flex:1;"
				onclick={() => {
					appState.mobileMenuOpen = false;
					appState.supportOpen = true;
				}}
			>
				♡ {t.supportBtn}
			</button>
		</div>
	</div>
{/if}
