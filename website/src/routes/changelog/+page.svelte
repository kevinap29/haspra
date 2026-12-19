<script lang="ts">
	import { tick } from 'svelte';
	import { browser } from '$app/environment';
	import { page } from '$app/state';
	import {
		CHANGELOG_CATEGORY_STYLES,
		CHANGELOG_RELEASES,
		countChangelogCategories,
		filterChangelogReleases,
		parseInlineCode,
		type ChangelogCategory,
		type ChangelogFilter
	} from '$lib/changelog';
	import SeoHead from '$lib/components/SeoHead.svelte';
	import { EXTERNAL_LINKS } from '$lib/constants';
	import { buildChangelogJsonLd } from '$lib/seo';
	import { appState } from '$lib/state.svelte';

	const changelogJsonLd = buildChangelogJsonLd(CHANGELOG_RELEASES);
	const categoryCounts = countChangelogCategories(CHANGELOG_RELEASES);

	let selectedCategory = $state<ChangelogFilter>('all');
	let searchQuery = $state('');
	let selectedJump = $state<string | null>(null);
	let searchInputEl = $state<HTMLInputElement | undefined>(undefined);

	let lang = $derived(appState.lang);
	let t = $derived(appState.t);

	let activeJump = $derived.by(() => {
		if (selectedJump) return selectedJump;
		const hash = page.url.hash.replace(/^#/, '');
		if (hash && CHANGELOG_RELEASES.some((rel) => rel.id === hash)) {
			return hash;
		}
		return CHANGELOG_RELEASES[0]?.id ?? 'v1.0.2';
	});

	let filteredReleases = $derived(
		filterChangelogReleases(CHANGELOG_RELEASES, selectedCategory, searchQuery)
	);

	let filterDefs = $derived<Array<{ id: ChangelogFilter; label: string; dot: string | null }>>([
		{ id: 'all', label: t.changelogFilterAll, dot: null },
		{ id: 'security', label: t.changelogCatSecurity, dot: CHANGELOG_CATEGORY_STYLES.security.dotColor },
		{ id: 'fixed', label: t.changelogCatFixed, dot: CHANGELOG_CATEGORY_STYLES.fixed.dotColor },
		{ id: 'added', label: t.changelogCatAdded, dot: CHANGELOG_CATEGORY_STYLES.added.dotColor },
		{ id: 'changed', label: t.changelogCatChanged, dot: CHANGELOG_CATEGORY_STYLES.changed.dotColor }
	]);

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
		selectedJump = id;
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
</script>

{#snippet inlineTokens(raw: string)}
	{#each parseInlineCode(raw) as part, idx (idx)}
		{#if part.isCode}
			<code class="inline-code">{part.text}</code>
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
<section class="hero-wrap changelog-hero">
	<div class="container">
		<div class="section-kicker">{t.changelogKicker}</div>
		<h1 class="changelog-hero-title">
			{t.changelogTitlePre}
			<span class="accent">{t.changelogTitleAccent}</span>
		</h1>
		<p class="changelog-hero-sub">{t.changelogSub}</p>

		<div class="hero-action-strip">
			<div class="upgrade-copy-box">
				<code class="upgrade-copy-cmd">haspra update</code>
				<button
					type="button"
					class="btn btn-sm btn-primary"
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
				class="btn"
			>
				{t.changelogGithubReleases} ↗
			</a>

			<div class="status-pills-row">
				<span class="pill pill-emerald mono">✓ {t.changelogTestsPassing}</span>
				<span class="pill pill-teal mono">Apache 2.0</span>
			</div>
		</div>
	</div>
</section>

<!-- Sticky Interactive Filter Toolbar -->
<div class="toolbar-wrap" role="region" aria-label="Changelog Filters">
	<div class="container toolbar-grid">
		<div class="filter-pills-row" role="group" aria-label="Filter by Change Category">
			{#each filterDefs as def (def.id)}
				{@const isActive = selectedCategory === def.id}
				<button
					type="button"
					class={['filter-pill-btn', { active: isActive }]}
					aria-pressed={isActive}
					onclick={() => (selectedCategory = def.id)}
				>
					{#if def.dot}
						<span
							class="cat-dot"
							style:background={isActive ? '#ffffff' : def.dot}
							aria-hidden="true"
						></span>
					{/if}
					<span>{def.label}</span>
					<span class="count-tag">{categoryCounts[def.id]}</span>
				</button>
			{/each}
		</div>

		<div class="toolbar-controls-right">
			<div class="inline-search-box">
				<svg
					class="inline-search-icon"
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
					class="inline-search-input"
					placeholder={t.changelogSearchPlaceholder}
					aria-label="Filter changelog items by keyword"
				/>
				{#if searchQuery.length > 0}
					<button
						type="button"
						class="inline-search-clear"
						aria-label="Clear filter search"
						onclick={clearSearch}
					>
						✕
					</button>
				{/if}
			</div>

			<div class="version-jump-group" role="group" aria-label="Jump to Version">
				{#each CHANGELOG_RELEASES as rel (rel.id)}
					<button
						type="button"
						class={['version-jump-pill', { active: activeJump === rel.id }]}
						onclick={() => jumpToVersion(rel.id)}
					>
						{rel.version}
					</button>
				{/each}
			</div>
		</div>
	</div>
</div>

<!-- Main Timeline Section -->
<section class="timeline-section" id="changelog">
	<div class="container">
		<div class="timeline-list" aria-live="polite">
			{#if filteredReleases.length === 0}
				<div class="state-card">
					<span class="pill pill-amber mono">0 MATCHES</span>
					<h2 class="state-card-title">{t.changelogEmptyTitle}</h2>
					<p class="state-card-desc">{t.changelogEmptyDesc}</p>
					<button type="button" class="btn btn-primary" onclick={resetFilters}>
						{t.changelogResetFilters}
					</button>
				</div>
			{:else}
				{#each filteredReleases as rel (rel.id)}
					<article class="release-row" id={rel.id}>
						<!-- Left Sticky Meta Column -->
						<div class="release-meta-col">
							<div>
								<h2 class="release-version-title">{rel.version}</h2>
								<time class="release-date-line" datetime={rel.date}>{rel.date}</time>
							</div>

							<div class="release-badges-wrap">
								{#each rel.badges as badge (badge)}
									{#if badge === 'latest'}
										<span class="pill pill-teal">{t.changelogBadgeLatest}</span>
									{:else if badge === 'security'}
										<span class="pill pill-rose">{t.changelogBadgeSecurity}</span>
									{:else if badge === 'public'}
										<span class="pill pill-emerald">{t.changelogBadgePublic}</span>
									{/if}
								{/each}
								<span class="pill mono">{rel.tests} {t.changelogTestsLabel}</span>
							</div>

							<div class="release-meta-links">
								<a
									href={rel.releaseUrl}
									target="_blank"
									rel="noopener noreferrer"
									class="meta-link"
								>
									{t.changelogReleaseLink}
								</a>
								{#if rel.compareUrl && rel.compareLabel}
									<a
										href={rel.compareUrl}
										target="_blank"
										rel="noopener noreferrer"
										class="meta-link"
									>
										{t.changelogComparePrefix} {rel.compareLabel} ↗
									</a>
								{/if}
								<a
									href={rel.shaUrl}
									target="_blank"
									rel="noopener noreferrer"
									class="meta-link mono"
								>
									{t.changelogShaLink}
								</a>
							</div>
						</div>

						<!-- Right Release Card -->
						<div class="release-card">
							<h3 class="release-summary-head">{rel.summary[lang]}</h3>

							<div class="release-groups">
								{#each rel.groups as grp (grp.category)}
									{@const catStyle = CHANGELOG_CATEGORY_STYLES[grp.category]}
									<section>
										<div class="group-header">
											<span class={`pill ${catStyle.pillClass}`}>
												{getCategoryLabel(grp.category)}
											</span>
											<span class="mono group-count">{grp.items.length}</span>
										</div>

										<ul class="changelog-items">
											{#each grp.items as item (item.lead.en)}
												<li class="changelog-item">
													<strong>{@render inlineTokens(item.lead[lang])}</strong>
													{@render inlineTokens(item.text[lang])}
													{#if item.subItems && item.subItems.length > 0}
														<ul class="changelog-sublist">
															{#each item.subItems as sub (sub.en)}
																<li>{@render inlineTokens(sub[lang])}</li>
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
								<details class="upgrade-details">
									<summary>
										<span>{t.changelogUpgradeTitle} ({rel.version})</span>
										<span class="pill pill-teal mono">CLI + SHA-256</span>
									</summary>
									<div class="upgrade-details-body">
										<div>{t.changelogUpgradeCmdNote}</div>
										<div class="code-snippet-row">
											<code>haspra update</code>
											<button
												type="button"
												class="btn btn-sm"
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
	</div>
</section>
