<script lang="ts">
	import { goto } from '$app/navigation';
	import type { Attachment } from 'svelte/attachments';
	import { searchDocs, type SearchMatch } from '#lib/docs.ts';
	import { docHref } from '#lib/paths.ts';
	import { appState } from '#lib/state.svelte.ts';
	import { BTN_SM, KBD_BADGE, MODAL_DIALOG } from '#lib/ui/styles.ts';

	let inputEl: HTMLInputElement | undefined = undefined;
	let resultsEl: HTMLDivElement | undefined = undefined;
	let query = $state('');
	let rawSelectedIndex = $state(0);

	let results = $derived(searchDocs(appState.lang, query));
	let selectedIndex = $derived(
		results.length === 0 ? 0 : Math.min(rawSelectedIndex, results.length - 1)
	);

	function onGlobalKeyDown(e: KeyboardEvent) {
		if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
			e.preventDefault();
			const nextOpen = !appState.searchOpen;
			if (nextOpen) {
				query = '';
				rawSelectedIndex = 0;
			}
			appState.searchOpen = nextOpen;
		}
	}

	const searchDialog: Attachment<HTMLDialogElement> = (el) => {
		let timer: ReturnType<typeof setTimeout> | undefined;
		if (appState.searchOpen) {
			if (!el.open) {
				el.showModal();
			}
			timer = setTimeout(() => {
				inputEl?.focus();
			}, 20);
		} else if (el.open) {
			el.close();
		}

		return () => {
			if (timer !== undefined) {
				clearTimeout(timer);
			}
			if (el.open) {
				el.close();
			}
		};
	};

	const captureInput: Attachment<HTMLInputElement> = (el) => {
		inputEl = el;
		return () => {
			if (inputEl === el) inputEl = undefined;
		};
	};

	const captureResults: Attachment<HTMLDivElement> = (el) => {
		resultsEl = el;
		return () => {
			if (resultsEl === el) resultsEl = undefined;
		};
	};

	function scrollSelectedIntoView(idx: number) {
		const target = resultsEl?.querySelector<HTMLElement>(`[data-search-idx="${idx}"]`);
		target?.scrollIntoView({ block: 'nearest' });
	}

	function handleInputKeydown(e: KeyboardEvent) {
		if (results.length === 0) return;
		if (e.key === 'ArrowDown') {
			e.preventDefault();
			rawSelectedIndex = (selectedIndex + 1) % results.length;
			scrollSelectedIntoView(rawSelectedIndex);
		} else if (e.key === 'ArrowUp') {
			e.preventDefault();
			rawSelectedIndex = (selectedIndex - 1 + results.length) % results.length;
			scrollSelectedIntoView(rawSelectedIndex);
		} else if (e.key === 'Home') {
			e.preventDefault();
			rawSelectedIndex = 0;
			scrollSelectedIntoView(0);
		} else if (e.key === 'End') {
			e.preventDefault();
			rawSelectedIndex = results.length - 1;
			scrollSelectedIntoView(rawSelectedIndex);
		} else if (e.key === 'Enter') {
			e.preventDefault();
			const match = results[selectedIndex];
			if (match) {
				void selectMatch(match);
			}
		}
	}

	function handleClose() {
		query = '';
		rawSelectedIndex = 0;
		appState.searchOpen = false;
	}

	function handleBackdropClick(e: MouseEvent) {
		if (e.target === e.currentTarget) {
			handleClose();
		}
	}

	async function selectMatch(match: SearchMatch) {
		handleClose();
		await goto(docHref(appState.lang, match.slug, match.headingId));
		if (match.headingId) {
			const target = document.getElementById(match.headingId);
			target?.scrollIntoView({ behavior: 'smooth' });
		}
	}
</script>

<svelte:window onkeydown={onGlobalKeyDown} />

<dialog
	{@attach searchDialog}
	class={MODAL_DIALOG}
	aria-label={appState.t.searchBtn}
	onclose={handleClose}
	onclick={handleBackdropClick}
>
	<div
		class="flex items-center gap-2.5 border-b border-slate-200 px-4 py-3 dark:border-zinc-800"
	>
		<svg
			width="16"
			height="16"
			viewBox="0 0 24 24"
			fill="none"
			stroke="currentColor"
			stroke-width="2"
			stroke-linecap="round"
			stroke-linejoin="round"
			class="shrink-0 text-teal-600 dark:text-teal-400"
			aria-hidden="true"
		>
			<circle cx="11" cy="11" r="7" />
			<path d="m20 20-3.5-3.5" />
		</svg>
		<input
			{@attach captureInput}
			bind:value={query}
			type="text"
			class="min-w-0 flex-1 border-0 bg-transparent text-sm text-slate-900 placeholder:text-slate-400 focus:outline-none dark:text-zinc-100 dark:placeholder:text-zinc-500"
			placeholder={appState.t.searchPlaceholder}
			aria-label={appState.t.searchPlaceholder}
			aria-activedescendant={results.length > 0 ? `search-opt-${selectedIndex}` : undefined}
			oninput={() => (rawSelectedIndex = 0)}
			onkeydown={handleInputKeydown}
		/>
		<button
			type="button"
			class={BTN_SM}
			aria-label="Close Search"
			onclick={handleClose}
		>
			ESC
		</button>
	</div>

	<div
		{@attach captureResults}
		class="flex max-h-[55vh] flex-col gap-1 overflow-y-auto p-2.5"
		role="listbox"
		aria-label="Search Results"
	>
		{#if results.length === 0}
			<div class="p-4 text-center text-sm text-slate-500 dark:text-zinc-500">
				{appState.t.searchEmpty}
			</div>
		{:else}
			{#each results as match, idx (`${match.slug}:${match.headingId ?? 'root'}`)}
				<button
					id={`search-opt-${idx}`}
					data-search-idx={idx}
					type="button"
					class="flex w-full cursor-pointer flex-col gap-0.5 rounded-lg border px-3 py-2.5 text-left transition-colors {idx ===
					selectedIndex
						? 'border-teal-500/45 bg-teal-500/10 dark:bg-teal-500/12'
						: 'border-transparent bg-transparent hover:bg-slate-100 dark:hover:bg-obsidian-elevated'}"
					role="option"
					aria-selected={idx === selectedIndex}
					onmouseenter={() => (rawSelectedIndex = idx)}
					onclick={() => selectMatch(match)}
				>
					<div class="text-[13.5px] font-semibold text-teal-600 dark:text-teal-400">
						{match.title}
					</div>
					<div class="text-xs text-slate-600 dark:text-zinc-400">
						{match.sub}
					</div>
				</button>
			{/each}
		{/if}
	</div>

	<div
		class="flex flex-wrap items-center justify-between gap-2 border-t border-slate-200 bg-slate-50 px-4 py-2 text-[11px] text-slate-500 dark:border-zinc-800 dark:bg-obsidian-canvas dark:text-zinc-500"
	>
		<div class="flex items-center gap-2">
			<span class="inline-flex items-center gap-1">
				<kbd class={KBD_BADGE}>&#8593;</kbd><kbd class={KBD_BADGE}>&#8595;</kbd>
				<span>Navigate</span>
			</span>
			<span class="inline-flex items-center gap-1">
				<kbd class={KBD_BADGE}>&#8629;</kbd>
				<span>Open</span>
			</span>
		</div>
		<span class="font-mono tabular-nums">{results.length} result{results.length === 1 ? '' : 's'}</span>
	</div>
</dialog>
