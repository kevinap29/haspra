<script lang="ts">
	import { base } from '$app/paths';
	import { getSidebarGroups, type DocHeading, type ResolvedDocPage } from '$lib/docs';
	import { I18N } from '$lib/i18n';
	import { appState } from '$lib/state.svelte';
	import { BTN_SM, CONTAINER } from '$lib/ui/styles';

	interface Props {
		doc: ResolvedDocPage;
	}

	let { doc }: Props = $props();

	let mobileSidebarOpen = $state(false);
	let bodyEl: HTMLDivElement | undefined = $state();
	let domHeadings = $state<DocHeading[]>([]);
	let activeHeadingId = $state('');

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
		activeHeadingId = headingNodes[0]?.id ?? '';

		// 2. Scroll-spy active heading observer for right-hand "On This Page" TOC
		let observer: IntersectionObserver | null = null;
		if (headingNodes.length > 0 && typeof IntersectionObserver !== 'undefined') {
			const visibleSet = new Set<string>();
			observer = new IntersectionObserver(
				(entries) => {
					for (const entry of entries) {
						const id = (entry.target as HTMLElement).id;
						if (!id) continue;
						if (entry.isIntersecting) {
							visibleSet.add(id);
						} else {
							visibleSet.delete(id);
						}
					}
					if (visibleSet.size > 0) {
						const firstVisible = headingNodes.find((h) => visibleSet.has(h.id));
						if (firstVisible) {
							activeHeadingId = firstVisible.id;
						}
					} else {
						// Fallback: pick the last heading that scrolled above the top offset
						let lastAbove = headingNodes[0]?.id ?? '';
						for (const h of headingNodes) {
							if (h.getBoundingClientRect().top <= 110) {
								lastAbove = h.id;
							} else {
								break;
							}
						}
						activeHeadingId = lastAbove;
					}
				},
				{
					rootMargin: '-76px 0px -68% 0px',
					threshold: [0, 1]
				}
			);
			for (const h of headingNodes) {
				observer.observe(h);
			}
		}

		// 3. Attach / update localized Copy buttons on every rendered code block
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
				btn.className = `${BTN_SM} shrink-0`;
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
			observer?.disconnect();
			for (const dispose of cleanups) {
				dispose();
			}
		};
	});

	function handleWindowKeydown(e: KeyboardEvent) {
		if (e.key === 'Escape' && mobileSidebarOpen) {
			mobileSidebarOpen = false;
		}
	}
</script>

<svelte:window onkeydown={handleWindowKeydown} />

<section>
	<div class={CONTAINER}>
		<div
			class="grid grid-cols-1 items-start gap-4 pt-5 pb-12 min-[821px]:grid-cols-[240px_minmax(0,1fr)] min-[821px]:gap-8 min-[821px]:pt-7 min-[821px]:pb-16 min-[1121px]:grid-cols-[260px_minmax(0,1fr)_220px] [&>*]:min-w-0"
		>
			<!-- Mobile Sidebar Toggle -->
			<div class="mb-1 flex min-w-0 max-w-full items-center justify-between gap-2.5 min-[821px]:hidden">
				<button
					type="button"
					class="{BTN_SM} shrink-0"
					aria-expanded={mobileSidebarOpen}
					onclick={() => (mobileSidebarOpen = !mobileSidebarOpen)}
				>
					<svg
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
						{#if mobileSidebarOpen}
							<path d="M18 6 6 18M6 6l12 12" />
						{:else}
							<path d="M4 7h16M4 12h16M4 17h16" />
						{/if}
					</svg>
					<span>{t.docsMenuBtn}</span>
				</button>
				<span class="min-w-0 truncate text-right font-mono text-xs text-slate-500 dark:text-zinc-500">
					{doc.meta.title}
				</span>
			</div>

			<!-- Left Sidebar -->
			<aside
				class="{mobileSidebarOpen
					? 'block rounded-xl border border-slate-300 bg-white p-4 dark:border-zinc-700 dark:bg-obsidian-surface'
					: 'hidden'} min-[821px]:block min-[821px]:rounded-none min-[821px]:border-0 min-[821px]:bg-transparent min-[821px]:p-0"
				aria-label="Documentation Navigation"
			>
				<nav
					class="flex flex-col gap-[18px] min-[821px]:sticky min-[821px]:top-[84px] min-[821px]:max-h-[calc(100vh-108px)] min-[821px]:overflow-y-auto min-[821px]:pr-1"
				>
					{#each sidebarGroups as group (group.id)}
						<div>
							<div
								class="mb-2 ml-2.5 text-[11px] font-bold tracking-[0.08em] uppercase text-slate-500 dark:text-zinc-500"
							>
								{group.label}
							</div>
							<ul class="m-0 flex list-none flex-col gap-0.5 p-0">
								{#each group.items as item (item.slug)}
									<li>
										<a
											href="{base}/{doc.lang}/docs/{item.slug}/"
											class="block w-full rounded-md px-2.5 py-[7px] text-left text-[13px] transition-colors {item.slug ===
											doc.slug
												? 'bg-teal-500/14 font-semibold text-teal-600 dark:text-teal-400'
												: 'font-medium text-slate-600 hover:bg-slate-100 hover:text-slate-900 dark:text-zinc-400 dark:hover:bg-obsidian-elevated dark:hover:text-zinc-100'}"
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
			<article
				class="min-w-0 max-w-full rounded-2xl border border-slate-200 bg-white px-4 py-5 sm:px-8 sm:py-7 dark:border-zinc-800 dark:bg-obsidian-surface"
			>
				<div
					class="mb-2 font-mono text-[11.5px] font-semibold tracking-[0.06em] uppercase text-teal-600 dark:text-teal-400"
				>
					{doc.groupLabel}
				</div>
				<h1
					class="m-0 mb-2.5 text-[clamp(22px,4.5vw,30px)] leading-[1.2] font-extrabold tracking-[-0.025em] text-slate-900 dark:text-zinc-100"
				>
					{doc.meta.title}
				</h1>
				<p
					class="m-0 mb-5 border-b border-slate-200 pb-[18px] text-[15px] text-slate-600 dark:border-zinc-800 dark:text-zinc-400"
				>
					{doc.meta.lead}
				</p>

				<div class="docs-body" bind:this={bodyEl}>
					<DocComponent />
				</div>

				<nav
					class="mt-8 grid grid-cols-1 gap-4 border-t border-slate-200 pt-5 sm:grid-cols-2 dark:border-zinc-800"
					aria-label="Documentation Pagination"
				>
					{#if doc.prev}
						<a
							href="{base}/{doc.lang}/docs/{doc.prev.slug}/"
							class="flex min-w-0 flex-col gap-1 rounded-xl border border-slate-300 bg-slate-100 px-4 py-3.5 text-left break-words transition-colors hover:border-slate-400 hover:bg-slate-200 dark:border-zinc-700 dark:bg-obsidian-elevated dark:hover:border-zinc-500 dark:hover:bg-obsidian-hover"
						>
							<span class="text-[11.5px] font-semibold text-slate-500 dark:text-zinc-500">
								{t.prevPage}
							</span>
							<span class="text-sm font-semibold text-slate-900 dark:text-zinc-100">
								{doc.prev.title}
							</span>
						</a>
					{/if}

					{#if doc.next}
						<a
							href="{base}/{doc.lang}/docs/{doc.next.slug}/"
							class="flex min-w-0 flex-col items-end gap-1 rounded-xl border border-teal-500/40 bg-slate-100 px-4 py-3.5 text-right break-words transition-colors hover:border-teal-400 hover:bg-slate-200 dark:bg-obsidian-elevated dark:hover:bg-obsidian-hover {!doc.prev
								? 'sm:col-start-2'
								: ''}"
						>
							<span class="text-[11.5px] font-semibold text-slate-500 dark:text-zinc-500">
								{t.nextPage}
							</span>
							<span class="text-sm font-semibold text-slate-900 dark:text-zinc-100">
								{doc.next.title}
							</span>
						</a>
					{/if}
				</nav>
			</article>

			<!-- Right "On This Page" TOC -->
			<aside class="hidden min-[1121px]:block" aria-label={t.docsTocTitle}>
				<div class="sticky top-[84px] max-h-[calc(100vh-108px)] overflow-y-auto pr-1">
					<div
						class="mb-2.5 text-[11px] font-bold tracking-[0.08em] uppercase text-slate-500 dark:text-zinc-500"
					>
						{t.docsTocTitle}
					</div>
					<ul
						class="m-0 flex list-none flex-col gap-0.5 border-l border-slate-200 p-0 dark:border-zinc-800"
					>
						{#each tocHeadings as heading (heading.id)}
							<li>
								<a
									href="#{heading.id}"
									aria-current={activeHeadingId === heading.id ? 'location' : undefined}
									class="-ml-px block border-l-2 py-1 text-xs leading-snug transition-colors {heading.level ===
									3
										? 'pl-5'
										: 'pl-3'} {activeHeadingId === heading.id
										? 'border-teal-500 font-semibold text-teal-600 dark:text-teal-400'
										: 'border-transparent text-slate-500 hover:border-slate-300 hover:text-slate-900 dark:text-zinc-500 dark:hover:border-zinc-700 dark:hover:text-zinc-200'}"
									onclick={() => (activeHeadingId = heading.id)}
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
