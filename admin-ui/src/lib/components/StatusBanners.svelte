<script lang="ts">
	import type { AdminConsoleStore } from '../state/console.svelte';
	import { BADGE_AMBER, BTN_XS, BTN_XS_ROSE, BTN_XS_TEAL } from '../ui/styles';
	import { formatRemainingTtl } from '../utils/format';

	let { store }: { store: AdminConsoleStore } = $props();

	let mode = $derived(store.state?.mode);
	let host = $derived(store.state?.host);
	let showAuto = $derived(Boolean(mode && mode.autoApproveMode !== 'off'));
	let autoLabel = $derived(
		mode?.autoApproveMode === 'full'
			? 'AUTO-APPROVE ACTIVE (Full \u00B7 Global)'
			: 'AUTO-APPROVE ACTIVE (Safe \u00B7 Global)'
	);
	let fullTtlBadge = $derived(
		mode?.autoApproveMode === 'full'
			? formatRemainingTtl(mode.autoApproveFullExpiresUtc, store.nowMs)
			: null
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
	let showOption1aBanner = $derived(
		Boolean(
			host?.builtInSdlcPackAvailable &&
				!host.sdlcBundlePath &&
				(host.useBuiltInSdlcPack === null || host.useBuiltInSdlcPack === undefined) &&
				!store.option1aBannerDismissed
		)
	);

	const BANNER_BASE =
		'flex shrink-0 flex-wrap items-center justify-between gap-x-3 gap-y-1.5 border-b px-4 py-[7px] text-xs';
	const BANNER_AMBER = `${BANNER_BASE} border-amber-500/35 bg-amber-100 text-amber-800 dark:bg-amber-500/14 dark:text-amber-400`;
	const BANNER_TEAL = `${BANNER_BASE} border-teal-500/35 bg-teal-50 text-teal-900 dark:bg-teal-500/14 dark:text-teal-300`;
	const BANNER_ROSE = `${BANNER_BASE} border-rose-600/45 bg-rose-100 text-rose-800 dark:bg-rose-600/16 dark:text-rose-300`;
</script>

{#if showOption1aBanner}
	<div id="banner-sdlc-option1a" class={BANNER_TEAL}>
		<div>
			<strong>Built-In SDLC Pack Ready (v1.1+)</strong> &mdash; Enable zero-Node native guardrails,
			native <code class="font-mono">verify_gate</code>, and 20 bundled SDLC agents/rules/skills
			with 1 click.
		</div>
		<div class="flex items-center gap-1.5">
			<button
				id="btn-banner-enable-builtin-sdlc"
				type="button"
				class={BTN_XS_TEAL}
				disabled={store.isBusy('sdlc-bundle')}
				onclick={() => store.enableBuiltInSdlcPack()}
			>
				Enable Built-In Pack
			</button>
			<button
				id="btn-banner-keep-silentskip"
				type="button"
				class={BTN_XS}
				disabled={store.isBusy('sdlc-bundle')}
				onclick={() => store.keepSilentSkipSdlc()}
			>
				Keep SilentSkip
			</button>
		</div>
	</div>
{/if}

{#if showAuto}
	<div id="banner-auto-approve" class={BANNER_AMBER}>
		<div class="flex flex-wrap items-center gap-2">
			<span>
				<strong id="banner-auto-label">{autoLabel}</strong> &mdash; Gate 2 Hard Guardrails remain enforced.
			</span>
			{#if fullTtlBadge}
				<span
					id="banner-full-ttl"
					class="{BADGE_AMBER} font-mono tabular-nums"
					title={`Auto-downgrades to OFF at ${mode?.autoApproveFullExpiresUtc ?? ''}`}
				>
					Auto-OFF: {fullTtlBadge}
				</span>
			{/if}
		</div>
		<div id="banner-lb-counters" class="font-mono tabular-nums">{lbCounters}</div>
		<button
			id="btn-banner-auto-off"
			type="button"
			class={BTN_XS}
			disabled={store.isBusy('auto-approve')}
			onclick={() => store.setAutoApprove('off')}
		>
			Switch to OFF
		</button>
	</div>
{/if}

{#if isPaused}
	<div id="banner-paused" class={BANNER_ROSE} aria-live="assertive">
		<div>
			<strong>ALL MCP CALLS PAUSED</strong> &mdash; Gate 1 rejects all new tool calls (<code
				class="font-mono">Haspra is paused by user</code
			>).
		</div>
		<button
			id="btn-banner-resume"
			type="button"
			class={BTN_XS_ROSE}
			disabled={store.isBusy('pause')}
			onclick={() => store.togglePause(false)}
		>
			Resume Calls
		</button>
	</div>
{/if}

{#if lbTriggered}
	<div id="banner-loop-breaker" class={BANNER_ROSE} aria-live="assertive">
		<div id="banner-lb-reason">
			{#if mode?.loopBreaker?.reason}
				{mode.loopBreaker.reason}
			{:else}
				<strong>LOOP BREAKER TRIGGERED:</strong> Auto-Approve automatically reset to OFF and active session rules were cleared.
			{/if}
		</div>
		<button
			id="btn-banner-lb-dismiss"
			type="button"
			class={BTN_XS}
			disabled={store.isBusy('dismiss-lb')}
			onclick={() => store.dismissLoopBreaker()}
		>
			Dismiss
		</button>
	</div>
{/if}

{#if store.csrfExpiredMessage}
	<div id="banner-csrf-expired" class={BANNER_ROSE} aria-live="assertive">
		<div id="banner-csrf-msg">
			<strong>ADMIN SESSION EXPIRED (CSRF_INVALID): </strong>{store.csrfExpiredMessage}
		</div>
		<button
			id="btn-banner-csrf-reload"
			type="button"
			class={BTN_XS_ROSE}
			onclick={() => window.location.reload()}
		>
			Reload Page
		</button>
	</div>
{/if}
