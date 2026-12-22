<script lang="ts">
	import type { AdminConsoleStore } from '../state/console.svelte';
	import { formatElapsed } from '../utils/format';

	let { store }: { store: AdminConsoleStore } = $props();

	let procs = $derived(store.state?.activeProcesses ?? []);
	let guardKind = $derived(store.state?.host?.processGuardKind || '-');
</script>

<div id="active-processes-panel" class="flex shrink-0 flex-col gap-2">
	{#if !store.state}
		<div class="proc-idle">
			<span>Active Processes (...) &mdash; Connecting...</span>
			<span class="mono hint-text">-</span>
		</div>
	{:else if procs.length === 0}
		<div class="proc-idle">
			<span>Active Processes (0) &mdash; Idle</span>
			<span class="mono hint-text">{guardKind}</span>
		</div>
	{:else}
		{#each procs as p (p.pid)}
			{const elapsedMs = $derived(store.nowMs - new Date(p.startedUtc).getTime())}
			<div class="proc-card" data-proc-pid={p.pid}>
				<div class="flex items-center justify-between gap-2">
					<div class="flex min-w-0 items-center gap-2">
						<span class="spinner"></span>
						<span class="badge badge-teal mono">{p.workspace}</span>
						<span class="mono truncate">{p.commandSummary}</span>
					</div>
					<button
						type="button"
						class="btn btn-xs btn-rose"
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
				<div class="mono hint-text flex gap-2.5">
					<span>PID {p.pid}</span>
					<span>&middot; {p.processGuard}</span>
					<span data-proc-timer={p.pid}>&middot; {formatElapsed(elapsedMs)}</span>
				</div>
				<div class="proc-tail">{(p.tailLines ?? []).join('\n')}</div>
			</div>
		{/each}
	{/if}
</div>
