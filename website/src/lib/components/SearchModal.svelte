<script lang="ts">
	import { goto } from '$app/navigation';
	import { base } from '$app/paths';
	import { searchDocs, type SearchMatch } from '$lib/docs';
	import { appState } from '$lib/state.svelte';

	let dialogEl: HTMLDialogElement | undefined = $state();
	let inputEl: HTMLInputElement | undefined = $state();
	let query = $state('');

	let results = $derived(searchDocs(appState.lang, query));

	$effect(() => {
		function onKeyDown(e: KeyboardEvent) {
			if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
				e.preventDefault();
				appState.searchOpen = !appState.searchOpen;
			}
		}

		window.addEventListener('keydown', onKeyDown);
		return () => {
			window.removeEventListener('keydown', onKeyDown);
		};
	});

	$effect(() => {
		if (!dialogEl) return;
		if (appState.searchOpen) {
			query = '';
			if (!dialogEl.open) {
				dialogEl.showModal();
			}
			const timer = setTimeout(() => {
				inputEl?.focus();
			}, 20);
			return () => clearTimeout(timer);
		} else if (dialogEl.open) {
			dialogEl.close();
		}
	});

	function handleClose() {
		appState.searchOpen = false;
	}

	function handleBackdropClick(e: MouseEvent) {
		if (e.target === dialogEl) {
			appState.searchOpen = false;
		}
	}

	async function selectMatch(match: SearchMatch) {
		appState.searchOpen = false;
		const hash = match.headingId ? `#${match.headingId}` : '';
		await goto(`${base}/${appState.lang}/docs/${match.slug}/${hash}`);
		if (match.headingId) {
			const target = document.getElementById(match.headingId);
			target?.scrollIntoView({ behavior: 'smooth' });
		}
	}
</script>

<dialog
	bind:this={dialogEl}
	class="modal"
	aria-label={appState.t.searchBtn}
	onclose={handleClose}
	onclick={handleBackdropClick}
>
	<div class="search-input-wrap">
		<span style="color:var(--teal-400); font-weight:700;" aria-hidden="true">⌕</span>
		<input
			bind:this={inputEl}
			bind:value={query}
			type="text"
			class="search-input"
			placeholder={appState.t.searchPlaceholder}
			aria-label={appState.t.searchPlaceholder}
		/>
		<button
			type="button"
			class="btn btn-sm"
			aria-label="Close Search"
			onclick={() => (appState.searchOpen = false)}
		>
			ESC
		</button>
	</div>

	<div class="search-results" role="listbox" aria-label="Search Results">
		{#if results.length === 0}
			<div style="padding:16px; color:var(--text-muted); text-align:center;">
				{appState.t.searchEmpty}
			</div>
		{:else}
			{#each results as match (`${match.slug}:${match.headingId ?? 'root'}`)}
				<button
					type="button"
					class="search-item"
					role="option"
					aria-selected="false"
					onclick={() => selectMatch(match)}
				>
					<div style="font-weight:600; font-size:13.5px; color:var(--teal-400);">
						{match.title}
					</div>
					<div style="font-size:12px; color:var(--text-secondary);">
						{match.sub}
					</div>
				</button>
			{/each}
		{/if}
	</div>
</dialog>
