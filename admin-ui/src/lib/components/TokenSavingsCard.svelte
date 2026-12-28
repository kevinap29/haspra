<script lang="ts">
	import type { AdminConsoleStore } from '../state/console.svelte';
	import { BADGE_EMERALD, BADGE_NEUTRAL, BADGE_TEAL, BTN_XS, HINT_TEXT } from '../ui/styles';

	let { store }: { store: AdminConsoleStore } = $props();

	let telemetry = $derived(store.state?.telemetry ?? null);
	let estTokensSaved = $derived(telemetry?.estimatedTokensSaved ?? 0);
	let savingsPercent = $derived(telemetry?.savingsPercent ?? 0);
	let savedBytes = $derived(telemetry?.savedBytes ?? 0);
	let totalRawBytes = $derived(telemetry?.totalRawBytes ?? 0);
	let totalReturnedBytes = $derived(telemetry?.totalReturnedBytes ?? 0);
	let spillCount = $derived(telemetry?.spillCount ?? 0);
	let grossSavedBytes = $derived(telemetry?.grossSavedBytes ?? savedBytes);
	let spillReadBytes = $derived(telemetry?.spillReadBytes ?? 0);
	let spillReadCalls = $derived(telemetry?.spillReadCalls ?? 0);
	let topTool = $derived(telemetry?.byTool?.[0] ?? null);
	let savingsTooltip = $derived(
		`Net savings (~4 bytes/token). Gross withheld: ${formatBytesCompact(grossSavedBytes)} · Spill reads: ${formatBytesCompact(spillReadBytes)} (${spillReadCalls})`
	);

	function formatBytesCompact(bytes: number): string {
		if (!bytes || bytes <= 0) return '0 B';
		if (bytes < 1024) return `${bytes} B`;
		if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
		return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
	}

	function formatTokensCompact(tokens: number): string {
		if (!tokens || tokens <= 0) return '0';
		if (tokens < 1000) return String(tokens);
		if (tokens < 1_000_000) return `${(tokens / 1000).toFixed(1)}k`;
		return `${(tokens / 1_000_000).toFixed(2)}M`;
	}
</script>

<div
	id="token-savings-card"
	class="flex min-w-0 shrink-0 flex-col gap-1.5 rounded-lg border border-slate-200 bg-white px-3 py-2 text-xs dark:border-zinc-800 dark:bg-obsidian-surface"
>
	<div class="flex min-w-0 flex-wrap items-center justify-between gap-x-2 gap-y-1">
		<div class="flex min-w-0 items-center gap-2">
			<span class="font-semibold text-slate-900 dark:text-zinc-100">Token Savings (30d)</span>
			{#if !store.state}
				<span class="{BADGE_NEUTRAL} tabular-nums">...</span>
			{:else if estTokensSaved > 0}
				<span
					id="telemetry-tokens-saved"
					title={savingsTooltip}
					class="{BADGE_EMERALD} font-mono tabular-nums"
				>
					~{formatTokensCompact(estTokensSaved)} tokens ({savingsPercent.toFixed(1)}%)
				</span>
			{:else}
				<span
					id="telemetry-tokens-saved"
					title={savingsTooltip}
					class="{BADGE_TEAL} font-mono tabular-nums"
				>
					0 saved
				</span>
			{/if}
		</div>

		<button
			id="btn-refresh-telemetry"
			type="button"
			class={BTN_XS}
			disabled={store.isBusy('telemetry')}
			onclick={() => store.refreshTelemetry()}
		>
			Refresh
		</button>
	</div>

	<div class="{HINT_TEXT} flex min-w-0 flex-wrap items-center gap-x-2.5 gap-y-1 font-mono tabular-nums">
		<span>Raw: {formatBytesCompact(totalRawBytes)}</span>
		<span>&rarr;</span>
		<span>Inline: {formatBytesCompact(totalReturnedBytes)}</span>
		<span>&middot; Net Saved: {formatBytesCompact(savedBytes)}</span>
		<span>&middot; Spills: {spillCount}</span>
		{#if spillReadCalls > 0}
			<span>&middot; Spill reads: {formatBytesCompact(spillReadBytes)} ({spillReadCalls})</span>
		{/if}
		{#if topTool && topTool.savedBytes > 0}
			<span>&middot; Top: {topTool.tool} (~{formatTokensCompact(topTool.estimatedTokensSaved)})</span>
		{/if}
	</div>
</div>
