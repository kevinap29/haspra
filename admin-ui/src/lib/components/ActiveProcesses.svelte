<script lang="ts">
	import type { AdminConsoleStore } from '../state/console.svelte';
	import { BADGE_TEAL, BTN_XS_ROSE, HINT_TEXT } from '../ui/styles';
	import { formatElapsed } from '../utils/format';

	let { store }: { store: AdminConsoleStore } = $props();

	let procs = $derived(store.state?.activeProcesses ?? []);
	let guardKind = $derived(store.state?.host?.processGuardKind || '-');
</script>

<div id="active-processes-panel" class="flex shrink-0 flex-col gap-2">
	{#if !store.state}
		<div
			class="flex min-w-0 shrink-0 flex-wrap items-center justify-between gap-x-2.5 gap-y-1.5 rounded-lg border border-slate-200 bg-white px-3 py-2 text-xs text-slate-600 dark:border-zinc-800 dark:bg-obsidian-surface dark:text-zinc-400"
		>
			<span>Active Processes (...) &mdash; Connecting...</span>
			<span class="{HINT_TEXT} font-mono tabular-nums">-</span>
		</div>
	{:else if procs.length === 0}
		<div
			class="flex min-w-0 shrink-0 flex-wrap items-center justify-between gap-x-2.5 gap-y-1.5 rounded-lg border border-slate-200 bg-white px-3 py-2 text-xs text-slate-600 dark:border-zinc-800 dark:bg-obsidian-surface dark:text-zinc-400"
		>
			<span>Active Processes (0) &mdash; Idle</span>
			<span class="{HINT_TEXT} font-mono tabular-nums">{guardKind}</span>
		</div>
	{:else}
		{#each procs as p (p.pid)}
			{const elapsedMs = $derived(store.nowMs - new Date(p.startedUtc).getTime())}
			<div
				class="flex max-w-full min-w-0 shrink-0 flex-col gap-1.5 rounded-lg border border-teal-500 bg-white px-3 py-2.5 dark:bg-obsidian-surface"
				data-proc-pid={p.pid}
			>
				<div class="flex min-w-0 flex-wrap items-center justify-between gap-x-2 gap-y-1">
					<div class="flex min-w-0 items-center gap-2">
						<span
							class="h-[13px] w-[13px] shrink-0 animate-spin rounded-full border-2 border-teal-400/25 border-t-teal-400"
						></span>
						<span class="{BADGE_TEAL} font-mono">{p.workspace}</span>
						<span class="truncate font-mono tabular-nums">{p.commandSummary}</span>
					</div>
					<button
						type="button"
						class={BTN_XS_ROSE}
						aria-label={`Force-Stop process ${p.pid}`}
						disabled={store.isBusy(`kill:${p.pid}`)}
						onclick={() => store.killProcess(p.pid)}
					>
						<svg
							width="12"
							height="12"
							viewBox="0 0 24 24"
							fill="none"
							stroke="currentColor"
							stroke-width="1.9"
							stroke-linecap="round"
							stroke-linejoin="round"
							aria-hidden="true"
						>
							<rect x="5" y="5" width="14" height="14" rx="2" />
						</svg>
						<span>Force-Stop</span>
					</button>
				</div>
				<div class="{HINT_TEXT} flex min-w-0 flex-wrap gap-x-2.5 gap-y-1 font-mono tabular-nums">
					<span>PID {p.pid}</span>
					<span>&middot; {p.processGuard}</span>
					<span data-proc-timer={p.pid}>&middot; {formatElapsed(elapsedMs)}</span>
				</div>
				<div
					class="max-w-full overflow-x-auto rounded-[5px] bg-obsidian-canvas px-2 py-1.5 font-mono text-[11px] leading-[1.4] whitespace-pre text-zinc-300"
				>
					{(p.tailLines ?? []).join('\n')}
				</div>
			</div>
		{/each}
	{/if}
</div>
