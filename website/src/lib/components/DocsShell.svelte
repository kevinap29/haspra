<script lang="ts">
	import { base } from '$app/paths';
	import { getSidebarGroups, type DocHeading, type ResolvedDocPage } from '$lib/docs';
	import { I18N } from '$lib/i18n';
	import { appState } from '$lib/state.svelte';

	interface Props {
		doc: ResolvedDocPage;
	}

	let { doc }: Props = $props();

	let mobileSidebarOpen = $state(false);
	let bodyEl: HTMLDivElement | undefined = $state();
	let domHeadings = $state<DocHeading[]>([]);

	let t = $derived(I18N[doc.lang]);
	let sidebarGroups = $derived(getSidebarGroups(doc.lang));
	let tocHeadings = $derived(domHeadings.length > 0 ? domHeadings : doc.meta.headings);
	let DocComponent = $derived(doc.component);

	$effect(() => {
		// Sync app language to active docs route language & reset mobile drawer on navigation
		appState.setLang(doc.lang);
		void doc.slug;
		mobileSidebarOpen = false;
	});

	$effect(() => {
		if (!bodyEl) return;
		// Track slug, lang, and copyLabel so copy buttons and TOC stay synced across route & lang switches
		void doc.slug;
		void doc.lang;
		const copyLabel = t.copyLabel;

		// 1. Collect live rendered headings for TOC
		const headingNodes = Array.from(bodyEl.querySelectorAll<HTMLHeadingElement>('h2[id], h3[id]'));
		domHeadings = headingNodes.map((h) => ({
			id: h.id,
			text: (h.textContent ?? '').trim(),
			level: h.tagName.toLowerCase() === 'h3' ? 3 : 2
		}));

		// 2. Attach / update localized Copy buttons on every rendered code block
		const cleanups: Array<() => void> = [];
		const codeBlocks = Array.from(bodyEl.querySelectorAll<HTMLElement>('.docs-code-block'));

		for (const block of codeBlocks) {
			const head = block.querySelector<HTMLElement>('.docs-code-head');
			const pre = block.querySelector<HTMLElement>('pre');
			if (!head || !pre) continue;

			let btn = head.querySelector<HTMLButtonElement>('button[data-copy-btn="true"]');
			if (!btn) {
				btn = document.createElement('button');
				btn.type = 'button';
				btn.className = 'btn btn-sm';
				btn.dataset.copyBtn = 'true';
				head.appendChild(btn);
			}
			btn.textContent = copyLabel;
			btn.setAttribute('aria-label', copyLabel);

			const onCopy = () => {
				const codeText = pre.textContent ?? '';
				void appState.copyText(codeText.trimEnd());
			};
			btn.addEventListener('click', onCopy);
			cleanups.push(() => btn?.removeEventListener('click', onCopy));
		}

		return () => {
			for (const dispose of cleanups) {
				dispose();
			}
		};
	});
</script>

<section>
	<div class="container">
		<div class="docs-layout">
			<!-- Mobile Sidebar Toggle -->
			<div class="docs-mobile-bar">
				<button
					type="button"
					class="btn btn-sm"
					aria-expanded={mobileSidebarOpen}
					onclick={() => (mobileSidebarOpen = !mobileSidebarOpen)}
				>
					☰ <span>{t.docsMenuBtn}</span>
				</button>
				<span class="mono" style="font-size:12px; color:var(--text-muted);">
					{doc.meta.title}
				</span>
			</div>

			<!-- Left Sidebar -->
			<aside
				class={['docs-sidebar-col', { 'open-mobile': mobileSidebarOpen }]}
				aria-label="Documentation Navigation"
			>
				<nav class="docs-sidebar">
					{#each sidebarGroups as group (group.id)}
						<div>
							<div class="docs-group-title">{group.label}</div>
							<ul class="docs-nav-list">
								{#each group.items as item (item.slug)}
									<li>
										<a
											href="{base}/{doc.lang}/docs/{item.slug}/"
											class={['docs-nav-btn', { active: item.slug === doc.slug }]}
											aria-current={item.slug === doc.slug ? 'page' : undefined}
											onclick={() => (mobileSidebarOpen = false)}
										>
											{item.title}
										</a>
									</li>
								{/each}
							</ul>
						</div>
					{/each}
				</nav>
			</aside>

			<!-- Center Article -->
			<article class="docs-article">
				<div class="docs-breadcrumb">{doc.groupLabel}</div>
				<h1 class="docs-h1">{doc.meta.title}</h1>
				<p class="docs-lead">{doc.meta.lead}</p>

				<div class="docs-body" bind:this={bodyEl}>
					<DocComponent />
				</div>

				<nav class="docs-pager" aria-label="Documentation Pagination">
					{#if doc.prev}
						<a href="{base}/{doc.lang}/docs/{doc.prev.slug}/" class="docs-pager-card">
							<span class="docs-pager-caption">{t.prevPage}</span>
							<span class="docs-pager-title">{doc.prev.title}</span>
						</a>
					{/if}

					{#if doc.next}
						<a
							href="{base}/{doc.lang}/docs/{doc.next.slug}/"
							class={['docs-pager-card next', { 'next-only': !doc.prev }]}
						>
							<span class="docs-pager-caption">{t.nextPage}</span>
							<span class="docs-pager-title">{doc.next.title}</span>
						</a>
					{/if}
				</nav>
			</article>

			<!-- Right "On This Page" TOC -->
			<aside class="docs-toc-col" aria-label={t.docsTocTitle}>
				<div class="docs-toc">
					<div class="docs-toc-title">{t.docsTocTitle}</div>
					<ul class="docs-toc-list">
						{#each tocHeadings as heading (heading.id)}
							<li>
								<a
									href="#{heading.id}"
									class={['docs-toc-link', { sub: heading.level === 3 }]}
								>
									{heading.text}
								</a>
							</li>
						{/each}
					</ul>
				</div>
			</aside>
		</div>
	</div>
</section>
