<script lang="ts">
	import { tick } from 'svelte';
	import { browser } from '$app/env';
	import { page } from '$app/state';
	import {
		CHANGELOG_CATEGORY_STYLES,
		CHANGELOG_RELEASES,
		countChangelogCategories,
		filterChangelogReleases,
		parseInlineCode,
		type ChangelogCategory,
		type ChangelogFilter
	} from '#lib/changelog.ts';
	import SeoHead from '#lib/components/SeoHead.svelte';
	import { EXTERNAL_LINKS } from '#lib/constants.ts';
	import { buildChangelogJsonLd } from '#lib/seo.ts';
	import { appState } from '#lib/state.svelte.ts';
	import {
		BTN_DEFAULT,
		BTN_PRIMARY,
		BTN_SM,
		BTN_SM_PRIMARY,
		CONTAINER,
		HERO_GLOW,
		INLINE_CODE,
		PILL_AMBER,
		PILL_EMERALD,
		PILL_NEUTRAL,
		PILL_ROSE,
		PILL_TEAL,
		pillToneClass,
		SECTION_KICKER
	} from '#lib/ui/styles.ts';

	const VISIBLE_RELEASES_DEFAULT = 6;

	const changelogJsonLd = buildChangelogJsonLd(CHANGELOG_RELEASES);
	const categoryCounts = countChangelogCategories(CHANGELOG_RELEASES);

	let selectedCategory = $state<ChangelogFilter>('all');
	let searchQuery = $state('');
	let observedVersionId = $state<string | null>(null);
	let showAllReleases = $state(false);
	let versionMenuOpen = $state(false);
	let versionFilterQuery = $state('');
	let rawVersionHighlightIdx = $state(0);

	let searchInputEl = $state<HTMLInputElement | undefined>(undefined);
	let timelineEl = $state<HTMLDivElement | undefined>(undefined);
	let versionMenuEl = $state<HTMLDivElement | undefined>(undefined);
	let versionFilterEl = $state<HTMLInputElement | undefined>(undefined);

	let lang = $derived(appState.lang);
	let t = $derived(appState.t);

	let activeJump = $derived.by(() => {
		if (observedVersionId) return observedVersionId;
		const hash = page.url.hash.replace(/^#/, '');
		if (hash && CHANGELOG_RELEASES.some((rel) => rel.id === hash)) {
			return hash;
		}
		return CHANGELOG_RELEASES[0]?.id ?? 'v1.0.8';
	});

	let filteredReleases = $derived(
		filterChangelogReleases(CHANGELOG_RELEASES, selectedCategory, searchQuery)
	);

	let hasOlderReleases = $derived(CHANGELOG_RELEASES.length > VISIBLE_RELEASES_DEFAULT);
	let activeIsOlder = $derived(
		CHANGELOG_RELEASES.findIndex((r) => r.id === activeJump) >= VISIBLE_RELEASES_DEFAULT
	);

	let sidebarReleases = $derived.by(() => {
		const q = versionFilterQuery.trim().toLowerCase();
		if (q) {
			return CHANGELOG_RELEASES.filter(
				(rel) => rel.version.toLowerCase().includes(q) || rel.date.toLowerCase().includes(q)
			);
		}
		if (showAllReleases || activeIsOlder) {
			return CHANGELOG_RELEASES;
		}
		return CHANGELOG_RELEASES.slice(0, VISIBLE_RELEASES_DEFAULT);
	});

	let dropdownReleases = $derived.by(() => {
		const q = versionFilterQuery.trim().toLowerCase();
		if (!q) return CHANGELOG_RELEASES;
		return CHANGELOG_RELEASES.filter(
			(rel) => rel.version.toLowerCase().includes(q) || rel.date.toLowerCase().includes(q)
		);
	});

	let versionHighlightIdx = $derived(
		dropdownReleases.length === 0
			? 0
			: Math.min(rawVersionHighlightIdx, dropdownReleases.length - 1)
	);

	let olderCount = $derived(Math.max(0, CHANGELOG_RELEASES.length - VISIBLE_RELEASES_DEFAULT));

	let filterDefs = $derived<Array<{ id: ChangelogFilter; label: string; dotClass: string | null }>>([
		{ id: 'all', label: t.changelogFilterAll, dotClass: null },
		{ id: 'security', label: t.changelogCatSecurity, dotClass: 'bg-rose-400' },
		{ id: 'fixed', label: t.changelogCatFixed, dotClass: 'bg-emerald-400' },
		{ id: 'added', label: t.changelogCatAdded, dotClass: 'bg-teal-400' },
		{ id: 'changed', label: t.changelogCatChanged, dotClass: 'bg-sky-400' }
	]);

	// Scroll-spy for right-hand Releases rail (mirrors DocsShell TOC)
	$effect(() => {
		if (!browser || !timelineEl) return;
		void filteredReleases.length;

		const articles = Array.from(timelineEl.querySelectorAll<HTMLElement>('article[id]'));
		if (articles.length === 0 || typeof IntersectionObserver === 'undefined') return;

		const visible = new Set<string>();
		const observer = new IntersectionObserver(
			(entries) => {
				for (const entry of entries) {
					const id = (entry.target as HTMLElement).id;
					if (!id) continue;
					if (entry.isIntersecting) {
						visible.add(id);
					} else {
						visible.delete(id);
					}
				}
				if (visible.size > 0) {
					const topVisible = articles.find((a) => visible.has(a.id));
					if (topVisible) observedVersionId = topVisible.id;
				} else {
					let lastAbove = articles[0]?.id ?? null;
					for (const a of articles) {
						if (a.getBoundingClientRect().top <= 150) {
							lastAbove = a.id;
						} else {
							break;
						}
					}
					if (lastAbove) observedVersionId = lastAbove;
				}
			},
			{
				rootMargin: '-128px 0px -65% 0px',
				threshold: [0, 0.25]
			}
		);

		for (const article of articles) {
			observer.observe(article);
		}
		return () => observer.disconnect();
	});

	// Close compact version dropdown on outside click or Escape
	$effect(() => {
		if (!browser || !versionMenuOpen) return;
		const timer = setTimeout(() => versionFilterEl?.focus(), 10);

		function onPointerDown(e: MouseEvent) {
			if (versionMenuEl && !versionMenuEl.contains(e.target as Node)) {
				versionMenuOpen = false;
			}
		}
		function onKeyDown(e: KeyboardEvent) {
			if (e.key === 'Escape') {
				versionMenuOpen = false;
			}
		}

		document.addEventListener('mousedown', onPointerDown);
		window.addEventListener('keydown', onKeyDown);
		return () => {
			clearTimeout(timer);
			document.removeEventListener('mousedown', onPointerDown);
			window.removeEventListener('keydown', onKeyDown);
		};
	});

	function getCategoryLabel(category: ChangelogCategory): string {
		switch (category) {
			case 'security':
				return t.changelogCatSecurity;
			case 'fixed':
				return t.changelogCatFixed;
			case 'added':
				return t.changelogCatAdded;
			case 'changed':
				return t.changelogCatChanged;
		}
	}

	function clearSearch() {
		searchQuery = '';
		searchInputEl?.focus();
	}

	function resetFilters() {
		selectedCategory = 'all';
		searchQuery = '';
	}

	async function jumpToVersion(id: string) {
		observedVersionId = id;
		versionMenuOpen = false;
		versionFilterQuery = '';
		rawVersionHighlightIdx = 0;
		if (!filteredReleases.some((rel) => rel.id === id)) {
			selectedCategory = 'all';
			searchQuery = '';
			await tick();
		}
		if (browser) {
			const targetEl = document.getElementById(id);
			targetEl?.scrollIntoView({ behavior: 'smooth', block: 'start' });
		}
	}

	function scrollVersionOption(idx: number) {
		if (!browser) return;
		const el = document.getElementById(`version-opt-${idx}`);
		el?.scrollIntoView({ block: 'nearest' });
	}

	function handleVersionFilterKeydown(e: KeyboardEvent) {
		if (e.key === 'Escape') {
			e.preventDefault();
			versionMenuOpen = false;
			return;
		}
		if (dropdownReleases.length === 0) return;
		if (e.key === 'ArrowDown') {
			e.preventDefault();
			rawVersionHighlightIdx = (versionHighlightIdx + 1) % dropdownReleases.length;
			scrollVersionOption(rawVersionHighlightIdx);
		} else if (e.key === 'ArrowUp') {
			e.preventDefault();
			rawVersionHighlightIdx =
				(versionHighlightIdx - 1 + dropdownReleases.length) % dropdownReleases.length;
			scrollVersionOption(rawVersionHighlightIdx);
		} else if (e.key === 'Home') {
			e.preventDefault();
			rawVersionHighlightIdx = 0;
			scrollVersionOption(0);
		} else if (e.key === 'End') {
			e.preventDefault();
			rawVersionHighlightIdx = dropdownReleases.length - 1;
			scrollVersionOption(rawVersionHighlightIdx);
		} else if (e.key === 'Enter') {
			e.preventDefault();
			const target = dropdownReleases[versionHighlightIdx];
			if (target) {
				void jumpToVersion(target.id);
			}
		}
	}

	const META_LINK =
		'text-xs text-slate-600 transition-colors hover:text-teal-600 hover:underline dark:text-zinc-400 dark:hover:text-teal-400';
</script>

{#snippet inlineTokens(raw: string)}
	{#each parseInlineCode(raw) as part, idx (idx)}
		{#if part.isCode}
			<code class={INLINE_CODE}>{part.text}</code>
		{:else}
			{part.text}
		{/if}
	{/each}
{/snippet}

<SeoHead
	title={t.pageTitleChangelog}
	description={t.pageDescChangelog}
	canonicalPath="/changelog/"
	{lang}
	type="website"
	jsonLd={changelogJsonLd}
/>

<!-- Hero / Header Band -->
<section class="{HERO_GLOW} py-8 sm:py-12">
	<div class={CONTAINER}>
		<div class={SECTION_KICKER}>{t.changelogKicker}</div>
		<h1
			class="my-2 text-[clamp(26px,5.5vw,40px)] leading-[1.15] font-extrabold tracking-[-0.03em] text-slate-900 dark:text-zinc-100"
		>
			{t.changelogTitlePre}
			<span class="text-teal-600 dark:text-teal-400">{t.changelogTitleAccent}</span>
		</h1>
		<p class="m-0 mb-5 max-w-[640px] text-[15px] leading-relaxed text-slate-600 dark:text-zinc-400">
			{t.changelogSub}
		</p>

		<div class="flex flex-wrap items-center gap-3">
			<div
				class="inline-flex max-w-full items-center gap-2.5 rounded-lg border border-slate-300 bg-white py-1.5 pr-1.5 pl-3 dark:border-zinc-700 dark:bg-obsidian-surface"
			>
				<code class="font-mono text-[12.5px] font-semibold text-teal-600 dark:text-teal-400">
					haspra update
				</code>
				<button
					type="button"
					class={BTN_SM_PRIMARY}
					aria-label="Copy haspra update command"
					onclick={() => appState.copyText('haspra update')}
				>
					{t.copyLabel}
				</button>
			</div>

			<a
				href="{EXTERNAL_LINKS.github}/releases"
				target="_blank"
				rel="noopener noreferrer"
				class={BTN_DEFAULT}
			>
				{t.changelogGithubReleases} &#8599;
			</a>

			<div class="flex flex-wrap items-center gap-2">
				<span class="{PILL_EMERALD} font-mono">
					<svg
						width="12"
						height="12"
						viewBox="0 0 24 24"
						fill="none"
						stroke="currentColor"
						stroke-width="2.5"
						stroke-linecap="round"
						stroke-linejoin="round"
						aria-hidden="true"
					>
						<path d="M20 6 9 17l-5-5" />
					</svg>
					<span>{t.changelogTestsPassing}</span>
				</span>
				<span class="{PILL_TEAL} font-mono">Apache 2.0</span>
			</div>
		</div>
	</div>
</section>

<!-- Sticky Interactive Filter Toolbar (Compact Single-Row) -->
<div
	class="sticky top-[60px] z-30 border-b border-slate-200 bg-slate-50/88 py-3 backdrop-blur-md dark:border-zinc-800 dark:bg-obsidian-canvas/85"
	role="region"
	aria-label="Changelog Filters"
>
	<div class="{CONTAINER} flex flex-wrap items-center justify-between gap-3">
		<div class="flex flex-wrap items-center gap-1.5" role="group" aria-label="Filter by Change Category">
			{#each filterDefs as def (def.id)}
				<button
					type="button"
					class="inline-flex cursor-pointer items-center gap-1.5 rounded-full border px-[11px] py-[5px] text-xs font-semibold transition-colors {selectedCategory ===
					def.id
						? 'border-teal-500 bg-teal-600 text-white'
						: 'border-slate-300 bg-white text-slate-600 hover:bg-slate-200 hover:text-slate-900 dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-400 dark:hover:bg-obsidian-hover dark:hover:text-zinc-100'}"
					aria-pressed={selectedCategory === def.id}
					onclick={() => (selectedCategory = def.id)}
				>
					{#if def.dotClass}
						<span
							class="h-[7px] w-[7px] shrink-0 rounded-full {selectedCategory === def.id
								? 'bg-white'
								: def.dotClass}"
							aria-hidden="true"
						></span>
					{/if}
					<span>{def.label}</span>
					<span class="font-mono text-[10.5px] opacity-85">{categoryCounts[def.id]}</span>
				</button>
			{/each}
		</div>

		<div class="flex min-w-0 flex-[1_1_100%] items-center justify-start gap-2 md:flex-[0_1_auto] md:justify-end">
			<div class="relative flex min-w-0 flex-1 items-center md:w-[270px] md:flex-none">
				<svg
					class="pointer-events-none absolute left-2.5 text-slate-500 dark:text-zinc-500"
					width="14"
					height="14"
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
				<input
					bind:this={searchInputEl}
					bind:value={searchQuery}
					type="search"
					class="w-full rounded-lg border border-slate-300 bg-white py-1.5 pr-[30px] pl-[30px] text-[12.5px] text-slate-900 transition-colors placeholder:text-slate-400 focus:border-teal-500 focus:outline-none dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-100 dark:placeholder:text-zinc-500"
					placeholder={t.changelogSearchPlaceholder}
					aria-label="Filter changelog items by keyword"
				/>
				{#if searchQuery.length > 0}
					<button
						type="button"
						class="absolute right-1.5 inline-flex h-5 w-5 cursor-pointer items-center justify-center rounded border-0 bg-slate-100 text-slate-600 transition-colors hover:bg-slate-200 hover:text-slate-900 dark:bg-obsidian-elevated dark:text-zinc-400 dark:hover:bg-obsidian-hover dark:hover:text-zinc-100"
						aria-label="Clear filter search"
						onclick={clearSearch}
					>
						<svg
							width="11"
							height="11"
							viewBox="0 0 24 24"
							fill="none"
							stroke="currentColor"
							stroke-width="2.5"
							stroke-linecap="round"
							stroke-linejoin="round"
							aria-hidden="true"
						>
							<path d="M18 6 6 18M6 6l12 12" />
						</svg>
					</button>
				{/if}
			</div>

			<!-- Compact Searchable Version Dropdown for Tablet/Mobile (< 1280px) -->
			<div bind:this={versionMenuEl} class="relative shrink-0 xl:hidden">
				<button
					type="button"
					class="inline-flex cursor-pointer items-center gap-1.5 rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 font-mono text-xs font-semibold text-slate-700 transition-colors hover:border-teal-500 hover:text-teal-600 dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-200 dark:hover:text-teal-400"
					aria-haspopup="listbox"
					aria-expanded={versionMenuOpen}
					aria-label={t.changelogReleasesTitle}
					onclick={() => {
						versionMenuOpen = !versionMenuOpen;
						if (versionMenuOpen) {
							versionFilterQuery = '';
							const activeIdx = CHANGELOG_RELEASES.findIndex((r) => r.id === activeJump);
							rawVersionHighlightIdx = activeIdx >= 0 ? activeIdx : 0;
						}
					}}
				>
					<span class="font-sans text-[11px] font-medium text-slate-500 dark:text-zinc-500">
						{t.changelogJumpLabel}:
					</span>
					<span class="text-teal-600 dark:text-teal-400">{activeJump}</span>
					<svg
						width="12"
						height="12"
						viewBox="0 0 24 24"
						fill="none"
						stroke="currentColor"
						stroke-width="2"
						stroke-linecap="round"
						stroke-linejoin="round"
						class="transition-transform {versionMenuOpen ? 'rotate-180' : ''}"
						aria-hidden="true"
					>
						<path d="m6 9 6 6 6-6" />
					</svg>
				</button>

				{#if versionMenuOpen}
					<div
						class="absolute right-0 z-40 mt-1.5 w-52 overflow-hidden rounded-xl border border-slate-300 bg-white shadow-xl dark:border-zinc-700 dark:bg-obsidian-surface"
						role="listbox"
						aria-label={t.changelogReleasesTitle}
					>
						<div class="border-b border-slate-200 p-2 dark:border-zinc-800">
							<input
								bind:this={versionFilterEl}
								bind:value={versionFilterQuery}
								type="search"
								class="w-full rounded-md border border-slate-300 bg-slate-50 px-2.5 py-1 font-mono text-xs text-slate-900 placeholder:text-slate-400 focus:border-teal-500 focus:outline-none dark:border-zinc-700 dark:bg-obsidian-canvas dark:text-zinc-100 dark:placeholder:text-zinc-500"
								placeholder={t.changelogVersionSearchPlaceholder}
								aria-label={t.changelogVersionSearchPlaceholder}
								aria-activedescendant={dropdownReleases.length > 0
									? `version-opt-${versionHighlightIdx}`
									: undefined}
								oninput={() => (rawVersionHighlightIdx = 0)}
								onkeydown={handleVersionFilterKeydown}
							/>
						</div>
						<div class="max-h-60 overflow-y-auto p-1">
							{#if dropdownReleases.length === 0}
								<div class="px-2.5 py-3 text-center text-xs text-slate-500 dark:text-zinc-500">
									0 matches
								</div>
							{:else}
								{#each dropdownReleases as rel, idx (rel.id)}
									<button
										id={`version-opt-${idx}`}
										type="button"
										role="option"
										aria-selected={activeJump === rel.id}
										class="flex w-full cursor-pointer items-center justify-between gap-2 rounded-md border px-2.5 py-1.5 text-left text-xs transition-colors {idx ===
										versionHighlightIdx
											? 'border-teal-500/45 bg-teal-500/14 font-semibold text-teal-600 dark:text-teal-400'
											: activeJump === rel.id
												? 'border-transparent bg-slate-100 font-semibold text-teal-600 dark:bg-obsidian-elevated dark:text-teal-400'
												: 'border-transparent text-slate-700 hover:bg-slate-100 dark:text-zinc-300 dark:hover:bg-obsidian-elevated'}"
										onmouseenter={() => (rawVersionHighlightIdx = idx)}
										onclick={() => jumpToVersion(rel.id)}
									>
										<span class="font-mono">{rel.version}</span>
										<span class="font-mono text-[10.5px] text-slate-500 dark:text-zinc-500">
											{rel.date}
										</span>
									</button>
								{/each}
							{/if}
						</div>
					</div>
				{/if}
			</div>
		</div>
	</div>
</div>

<!-- Main Timeline + Right-Hand Releases Sidebar -->
<section class="pt-9 pb-[72px]" id="changelog">
	<div class={CONTAINER}>
		<div class="grid grid-cols-1 items-start gap-8 xl:grid-cols-[minmax(0,1fr)_188px] [&>*]:min-w-0">
			<div bind:this={timelineEl} class="flex min-w-0 flex-col gap-9" aria-live="polite">
				{#if filteredReleases.length === 0}
					<div
						class="flex flex-col items-center gap-3 rounded-2xl border border-slate-300 bg-white px-6 py-9 text-center dark:border-zinc-700 dark:bg-obsidian-surface"
					>
						<span class="{PILL_AMBER} font-mono">0 MATCHES</span>
						<h2 class="m-0 text-lg font-bold text-slate-900 dark:text-zinc-100">
							{t.changelogEmptyTitle}
						</h2>
						<p class="m-0 max-w-md text-sm text-slate-600 dark:text-zinc-400">
							{t.changelogEmptyDesc}
						</p>
						<button type="button" class={BTN_PRIMARY} onclick={resetFilters}>
							{t.changelogResetFilters}
						</button>
					</div>
				{:else}
					{#each filteredReleases as rel (rel.id)}
						<article
							class="grid scroll-mt-[132px] grid-cols-1 items-start gap-3.5 min-[861px]:grid-cols-[200px_minmax(0,1fr)] min-[861px]:gap-6"
							id={rel.id}
						>
							<!-- Left Sticky Meta Column -->
							<div
								class="flex min-w-0 flex-row flex-wrap items-center justify-between gap-x-4 gap-y-2.5 border-b border-slate-200 pt-1 pb-2 min-[861px]:sticky min-[861px]:top-[132px] min-[861px]:flex-col min-[861px]:items-start min-[861px]:border-b-0 min-[861px]:pb-0 dark:border-zinc-800"
							>
								<div>
									<h2
										class="m-0 font-mono text-2xl font-extrabold tracking-[-0.02em] text-slate-900 dark:text-zinc-100"
									>
										{rel.version}
									</h2>
									<time class="block font-mono text-xs text-slate-500 dark:text-zinc-500" datetime={rel.date}>
										{rel.date}
									</time>
								</div>

								<div class="flex flex-wrap gap-1.5">
									{#each rel.badges as badge (badge)}
										{#if badge === 'latest'}
											<span class={PILL_TEAL}>{t.changelogBadgeLatest}</span>
										{:else if badge === 'security'}
											<span class={PILL_ROSE}>{t.changelogBadgeSecurity}</span>
										{:else if badge === 'public'}
											<span class={PILL_EMERALD}>{t.changelogBadgePublic}</span>
										{/if}
									{/each}
									<span class="{PILL_NEUTRAL} font-mono">{rel.tests} {t.changelogTestsLabel}</span>
								</div>

								<div class="flex flex-wrap gap-x-3 gap-y-1 min-[861px]:flex-col">
									<a
										href={rel.releaseUrl}
										target="_blank"
										rel="noopener noreferrer"
										class={META_LINK}
									>
										{t.changelogReleaseLink}
									</a>
									{#if rel.compareUrl && rel.compareLabel}
										<a
											href={rel.compareUrl}
											target="_blank"
											rel="noopener noreferrer"
											class={META_LINK}
										>
											{t.changelogComparePrefix} {rel.compareLabel} &#8599;
										</a>
									{/if}
									<a
										href={rel.shaUrl}
										target="_blank"
										rel="noopener noreferrer"
										class="{META_LINK} font-mono"
									>
										{t.changelogShaLink}
									</a>
								</div>
							</div>

							<!-- Center Release Card -->
							<div
								class="min-w-0 rounded-2xl border border-slate-300 bg-white p-4 sm:p-6 dark:border-zinc-700 dark:bg-obsidian-surface"
							>
								<h3
									class="m-0 mb-4 border-b border-slate-200 pb-3.5 text-base font-bold text-slate-900 sm:text-lg dark:border-zinc-800 dark:text-zinc-100"
								>
									{rel.summary[lang]}
								</h3>

								<div class="flex flex-col gap-5">
									{#each rel.groups as grp (grp.category)}
										<section>
											<div class="mb-2.5 flex items-center gap-2">
												<span class={pillToneClass(CHANGELOG_CATEGORY_STYLES[grp.category].pillClass)}>
													{getCategoryLabel(grp.category)}
												</span>
												<span class="font-mono text-[11px] text-slate-500 dark:text-zinc-500">
													{grp.items.length}
												</span>
											</div>

											<ul class="m-0 flex list-none flex-col gap-2.5 p-0">
												{#each grp.items as item (item.lead.en)}
													<li
														class="relative min-w-0 rounded-lg border border-slate-200 bg-slate-100 py-2.5 pr-3 pl-4 text-[13.5px] leading-relaxed break-words text-slate-600 before:absolute before:top-[17px] before:left-1.5 before:h-1 before:w-1 before:rounded-full before:bg-teal-500 before:content-[''] dark:border-zinc-800 dark:bg-obsidian-elevated dark:text-zinc-400"
													>
														<strong class="font-semibold text-slate-900 dark:text-zinc-100">
															{@render inlineTokens(item.lead[lang])}
														</strong>
														{@render inlineTokens(item.text[lang])}
														{#if item.subItems && item.subItems.length > 0}
															<ul
																class="mt-2 flex list-none flex-col gap-1.5 border-l-2 border-slate-300 pl-3 dark:border-zinc-700"
															>
																{#each item.subItems as sub (sub.en)}
																	<li class="min-w-0 text-[13px] break-words text-slate-600 dark:text-zinc-400">
																		{@render inlineTokens(sub[lang])}
																	</li>
																{/each}
															</ul>
														{/if}
													</li>
												{/each}
											</ul>
										</section>
									{/each}
								</div>

								{#if rel.hasUpgradeBlock}
									<details
										class="group mt-5 overflow-hidden rounded-xl border border-slate-300 bg-slate-100 dark:border-zinc-700 dark:bg-obsidian-code"
									>
										<summary
											class="flex cursor-pointer list-none flex-wrap items-center justify-between gap-2.5 bg-slate-100 px-3.5 py-[11px] text-[13px] font-semibold text-slate-900 select-none group-open:border-b group-open:border-slate-200 [&::-webkit-details-marker]:hidden dark:bg-obsidian-elevated dark:text-zinc-100 dark:group-open:border-zinc-800"
										>
											<span>{t.changelogUpgradeTitle} ({rel.version})</span>
											<span class="{PILL_TEAL} font-mono">CLI + SHA-256</span>
										</summary>
										<div
											class="flex flex-col gap-2.5 p-3.5 text-[12.5px] text-slate-600 dark:text-zinc-400"
										>
											<div>{t.changelogUpgradeCmdNote}</div>
											<div
												class="flex min-w-0 max-w-full items-center justify-between gap-2.5 rounded-md border border-slate-200 bg-white px-3 py-2 font-mono text-xs text-teal-600 dark:border-zinc-800 dark:bg-obsidian-surface dark:text-teal-400"
											>
												<code class="min-w-0 overflow-x-auto font-mono">haspra update</code>
												<button
													type="button"
													class="{BTN_SM} shrink-0"
													aria-label="Copy haspra update command"
													onclick={() => appState.copyText('haspra update')}
												>
													{t.copyLabel}
												</button>
											</div>
											<div>{t.changelogUpgradePlatformNote}</div>
											<div>{t.changelogUpgradeShaNote}</div>
										</div>
									</details>
								{/if}
							</div>
						</article>
					{/each}
				{/if}
			</div>

			<!-- Right Sticky Releases Rail (Desktop >= 1280px, Anti-Pileup) -->
			<aside class="hidden xl:block" aria-label={t.changelogReleasesTitle}>
				<div class="sticky top-[132px] max-h-[calc(100vh-156px)] overflow-y-auto pr-1">
					<div class="mb-2.5 flex items-center justify-between gap-2">
						<span
							class="text-[11px] font-bold tracking-[0.08em] uppercase text-slate-500 dark:text-zinc-500"
						>
							{t.changelogReleasesTitle}
						</span>
						<span class="font-mono text-[10.5px] text-slate-500 dark:text-zinc-500">
							{CHANGELOG_RELEASES.length}
						</span>
					</div>

					{#if CHANGELOG_RELEASES.length > 10}
						<div class="mb-2.5">
							<input
								bind:value={versionFilterQuery}
								type="search"
								class="w-full rounded-md border border-slate-300 bg-white px-2 py-1 font-mono text-[11px] text-slate-900 placeholder:text-slate-400 focus:border-teal-500 focus:outline-none dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-100 dark:placeholder:text-zinc-500"
								placeholder={t.changelogVersionSearchPlaceholder}
								aria-label={t.changelogVersionSearchPlaceholder}
							/>
						</div>
					{/if}

					<ul
						class="m-0 flex list-none flex-col gap-0.5 border-l border-slate-200 p-0 dark:border-zinc-800"
					>
						{#each sidebarReleases as rel (rel.id)}
							<li>
								<button
									type="button"
									aria-current={activeJump === rel.id ? 'location' : undefined}
									class="-ml-px flex w-full cursor-pointer items-center justify-between gap-2 border-0 border-l-2 bg-transparent py-1.5 pr-1 pl-3 text-left text-xs transition-colors {activeJump ===
									rel.id
										? 'border-l-teal-500 font-semibold text-teal-600 dark:text-teal-400'
										: 'border-l-transparent text-slate-500 hover:border-l-slate-300 hover:text-slate-900 dark:text-zinc-500 dark:hover:border-l-zinc-700 dark:hover:text-zinc-200'}"
									onclick={() => jumpToVersion(rel.id)}
								>
									<span class="font-mono">{rel.version}</span>
									<span class="font-mono text-[10px] opacity-70">{rel.date.slice(5)}</span>
								</button>
							</li>
						{/each}
					</ul>

					{#if hasOlderReleases && !versionFilterQuery.trim()}
						<button
							type="button"
							class="mt-2.5 inline-flex cursor-pointer items-center gap-1 rounded-md border border-slate-200 bg-slate-100 px-2.5 py-1 text-[11px] font-medium text-slate-600 transition-colors hover:border-teal-500/50 hover:text-teal-600 dark:border-zinc-800 dark:bg-obsidian-elevated dark:text-zinc-400 dark:hover:text-teal-400"
							onclick={() => (showAllReleases = !showAllReleases)}
						>
							{#if showAllReleases || activeIsOlder}
								<span>{t.changelogShowFewer}</span>
							{:else}
								<span>{t.changelogOlderReleases} (+{olderCount})</span>
							{/if}
						</button>
					{/if}
				</div>
			</aside>
		</div>
	</div>
</section>
