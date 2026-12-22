<script lang="ts">
	import type { AdminConsoleStore } from '../state/console.svelte';

	let { store }: { store: AdminConsoleStore } = $props();

	let mode = $derived(store.state?.mode);
	let showAuto = $derived(Boolean(mode && mode.autoApproveMode !== 'off'));
	let autoLabel = $derived(
		mode?.autoApproveMode === 'full'
			? 'AUTO-APPROVE ACTIVE (Full \u00B7 Global)'
			: 'AUTO-APPROVE ACTIVE (Safe \u00B7 Global)'
	);
	let lbCounters = $derived.by(() => {
		const lb = mode?.loopBreaker ?? {
			mutationsInWindow: 0,
			maxMutationsPerMinute: 10,
			consecutiveFailures: 0,
			maxConsecutiveFailures: 3
		};
		return `Mutations: ${lb.mutationsInWindow}/${lb.maxMutationsPerMinute} per 60s \u00B7 Consecutive Failures: ${lb.consecutiveFailures}/${lb.maxConsecutiveFailures}`;
	});
	let isPaused = $derived(Boolean(mode?.isPaused));
	let lbTriggered = $derived(Boolean(mode?.loopBreaker?.triggered));
</script>

{#if showAuto}
	<div id="banner-auto-approve" class="alert-banner alert-amber">
		<div>
			<strong id="banner-auto-label">{autoLabel}</strong> &mdash; Gate 2 Hard Guardrails remain enforced.
		</div>
		<div id="banner-lb-counters" class="mono tabular">{lbCounters}</div>
		<button
			id="btn-banner-auto-off"
			type="button"
			class="btn btn-xs"
			disabled={store.isBusy('auto-approve')}
			onclick={() => store.setAutoApprove('off')}
		>
			Switch to OFF
		</button>
	</div>
{/if}

{#if isPaused}
	<div id="banner-paused" class="alert-banner alert-rose" aria-live="assertive">
		<div>
			<strong>ALL MCP CALLS PAUSED</strong> &mdash; Gate 1 rejects all new tool calls (<code
				>Haspra is paused by user</code
			>).
		</div>
		<button
			id="btn-banner-resume"
			type="button"
			class="btn btn-xs btn-rose"
			disabled={store.isBusy('pause')}
			onclick={() => store.togglePause(false)}
		>
			Resume Calls
		</button>
	</div>
{/if}

{#if lbTriggered}
	<div id="banner-loop-breaker" class="alert-banner alert-rose" aria-live="assertive">
		<div id="banner-lb-reason">
			{#if mode?.loopBreaker?.reason}
				{mode.loopBreaker.reason}
			{:else}
				<strong>LOOP BREAKER TRIGGERED:</strong> Auto-Approve automatically reset to OFF.
			{/if}
		</div>
		<button
			id="btn-banner-lb-dismiss"
			type="button"
			class="btn btn-xs"
			disabled={store.isBusy('dismiss-lb')}
			onclick={() => store.dismissLoopBreaker()}
		>
			Dismiss
		</button>
	</div>
{/if}

{#if store.csrfExpiredMessage}
	<div id="banner-csrf-expired" class="alert-banner alert-rose" aria-live="assertive">
		<div id="banner-csrf-msg">
			<strong>ADMIN SESSION EXPIRED (CSRF_INVALID): </strong>{store.csrfExpiredMessage}
		</div>
		<button
			id="btn-banner-csrf-reload"
			type="button"
			class="btn btn-xs btn-rose"
			onclick={() => window.location.reload()}
		>
			Reload Page
		</button>
	</div>
{/if}
