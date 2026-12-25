<script lang="ts">
	import { appState } from '#lib/state.svelte.ts';
	import { CARD_SHADOW } from '#lib/ui/styles.ts';
</script>

{#if appState.toastMessage}
	<div
		class="fixed right-4 bottom-5 left-4 z-100 rounded-lg border border-teal-500/50 bg-white px-3.5 py-2.5 text-[13px] font-medium text-slate-900 sm:right-6 sm:bottom-6 sm:left-auto {CARD_SHADOW} dark:bg-obsidian-surface dark:text-zinc-100"
		role="status"
		aria-live="polite"
	>
		{appState.toastMessage}
	</div>
{/if}
