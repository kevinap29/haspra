<script lang="ts">
	import type { AdminConsoleStore } from '../state/console.svelte';
	import {
		BTN_DEFAULT,
		BTN_ICON,
		BTN_PAUSED,
		BTN_ROSE_OUTLINE,
		BTN_TEAL,
		DOT_AMBER,
		DOT_EMERALD,
		DOT_ROSE,
		DOT_TEAL,
		PILL_BASE
	} from '../ui/styles';

	let { store }: { store: AdminConsoleStore } = $props();

	let host = $derived(store.state?.host);
	let mode = $derived(store.state?.mode);
	let pendingCount = $derived(store.pendingCount);
	let procCount = $derived(store.activeProcessCount);
	let sessionRulesCount = $derived(store.state?.sessionRules?.length ?? 0);

	let osLabel = $derived(host ? `${host.version || '-'} \u00B7 ${host.osRid || '-'}` : '-');

	let mcpPill = $derived.by(() => {
		if (!store.state) {
			return { dotClass: DOT_AMBER, text: 'MCP \u2022 Connecting...' };
		}
		const mcpPort = host?.mcpPort ?? 5100;
		if (mode?.isPaused) {
			return { dotClass: DOT_ROSE, text: `MCP :${mcpPort} \u2022 PAUSED` };
		}
		if (procCount > 0) {
			return { dotClass: DOT_TEAL, text: `MCP :${mcpPort} \u2022 Executing (${procCount})` };
		}
		if (pendingCount > 0) {
			return { dotClass: DOT_AMBER, text: `MCP :${mcpPort} \u2022 ${pendingCount} Pending` };
		}
		return { dotClass: DOT_EMERALD, text: `MCP :${mcpPort} \u2022 Ready` };
	});

	let autoMode = $derived(mode?.autoApproveMode ?? 'off');
	let isPaused = $derived(Boolean(mode?.isPaused));

	const SEG_BTN_BASE =
		'cursor-pointer rounded border-0 px-[9px] py-[3px] text-[11px] font-semibold transition-colors disabled:cursor-not-allowed disabled:opacity-45';
	const SEG_BTN_IDLE =
		'bg-transparent text-slate-600 hover:text-slate-900 dark:text-zinc-400 dark:hover:text-zinc-100';
	const SEG_BTN_OFF = 'bg-slate-100 text-slate-900 dark:bg-obsidian-elevated dark:text-zinc-100';
	const SEG_BTN_SAFE = 'bg-amber-500/20 text-amber-700 dark:text-amber-400';
	const SEG_BTN_FULL = 'bg-amber-500/90 text-obsidian-canvas';
</script>

<header
	class="z-20 flex min-h-14 shrink-0 flex-wrap items-center justify-between gap-x-3 gap-y-2 border-b border-slate-200 bg-white px-3 py-2 lg:px-4 dark:border-zinc-800 dark:bg-obsidian-surface"
>
	<div class="flex min-w-0 flex-wrap items-center gap-x-2.5 gap-y-1.5">
		<div class="flex shrink-0 items-center gap-2">
			<svg
				class="h-6 w-6 shrink-0 text-teal-600 dark:text-teal-400"
				viewBox="0 0 24 24"
				fill="none"
				stroke="currentColor"
				stroke-width="1.9"
				stroke-linecap="round"
				stroke-linejoin="round"
				aria-hidden="true"
			>
				<rect x="2" y="5.5" width="5.5" height="13" rx="1.5" />
				<circle cx="4.75" cy="9.25" r="0.9" fill="currentColor" stroke="none" />
				<circle cx="4.75" cy="14.75" r="0.9" fill="currentColor" stroke="none" />
				<path d="M7.5 8.5h10a3.5 3.5 0 0 1 0 7h-10" />
				<path d="M16.5 5.5v3M16.5 15.5v3" />
				<circle cx="16.5" cy="12" r="1.65" />
			</svg>
			<span class="text-base font-bold tracking-[-0.02em]">Haspra</span>
		</div>
		<span id="hdr-os-pill" class="{PILL_BASE} font-mono tabular-nums">{osLabel}</span>
		<span id="hdr-mcp-pill" class="{PILL_BASE} font-mono tabular-nums">
			<span id="hdr-mcp-dot" class={mcpPill.dotClass}></span>
			<span id="hdr-mcp-text">{mcpPill.text}</span>
		</span>
	</div>

	<div class="flex min-w-0 flex-wrap items-center gap-2.5">
		<div
			class="inline-flex max-w-full flex-wrap items-center gap-0.5 rounded-md border border-slate-300 bg-slate-50 p-0.5 dark:border-zinc-700 dark:bg-obsidian-canvas"
			role="group"
			aria-label="Auto-Approve Mode"
		>
			<span class="px-1.5 text-[11px] font-medium text-slate-600 dark:text-zinc-400">
				Auto-Approve:
			</span>
			<button
				id="auto-off"
				type="button"
				class="{SEG_BTN_BASE} {autoMode === 'off' ? SEG_BTN_OFF : SEG_BTN_IDLE}"
				title="All mutating/CLI actions require manual approval"
				disabled={store.isBusy('auto-approve')}
				onclick={() => store.setAutoApprove('off')}
			>
				OFF
			</button>
			<button
				id="auto-safe"
				type="button"
				class="{SEG_BTN_BASE} {autoMode === 'safe' ? SEG_BTN_SAFE : SEG_BTN_IDLE}"
				title="Auto-approve edit/create/overwrite and standard checks; delete and non-standard CLI stay manual"
				disabled={store.isBusy('auto-approve')}
				onclick={() => store.setAutoApprove('safe')}
			>
				Safe
			</button>
			<button
				id="auto-full"
				type="button"
				class="{SEG_BTN_BASE} {autoMode === 'full' ? SEG_BTN_FULL : SEG_BTN_IDLE}"
				title="Auto-approve all actions passing Gate 2 Hard Guardrails (OAuth stays manual)"
				disabled={store.isBusy('auto-approve')}
				onclick={() => store.setAutoApprove('full')}
			>
				Full
			</button>
		</div>

		<button
			id="btn-session-rules"
			type="button"
			class={BTN_DEFAULT}
			onclick={() => {
				store.sessionDrawerOpen = true;
			}}
		>
			<span>
				Session Rules (<span id="session-rules-count" class="tabular-nums">{store.state ? sessionRulesCount : '...'}</span>)
			</span>
		</button>

		<button
			id="btn-pause"
			type="button"
			class={isPaused ? BTN_PAUSED : BTN_ROSE_OUTLINE}
			disabled={!store.state || store.isBusy('pause')}
			onclick={() => store.togglePause()}
		>
			{isPaused ? 'PAUSED \u2014 Click to Resume' : 'Pause All Calls'}
		</button>

		<button
			id="btn-notify"
			type="button"
			class={store.notifications.isActive ? BTN_TEAL : BTN_DEFAULT}
			disabled={store.notifications.permission === 'unsupported' || store.notifications.busy}
			aria-pressed={store.notifications.isActive ? 'true' : 'false'}
			title={store.notifications.buttonTitle}
			onclick={() => store.notifications.toggle()}
		>
			{store.notifications.buttonText}
		</button>

		<button
			id="btn-theme"
			type="button"
			class={BTN_ICON}
			aria-label="Toggle color theme"
			title="Toggle Dark / Light Mode"
			onclick={() => store.toggleTheme()}
		>
			{#if store.theme === 'dark'}
				<svg
					id="icon-sun"
					width="15"
					height="15"
					viewBox="0 0 24 24"
					fill="none"
					stroke="currentColor"
					stroke-width="2"
					stroke-linecap="round"
					stroke-linejoin="round"
					aria-hidden="true"
				>
					<circle cx="12" cy="12" r="4" />
					<path
						d="M12 2v2M12 20v2M4.93 4.93l1.41 1.41M17.66 17.66l1.41 1.41M2 12h2M20 12h2M6.34 17.66l-1.41 1.41M19.07 4.93l-1.41 1.41"
					/>
				</svg>
			{:else}
				<svg
					id="icon-moon"
					width="15"
					height="15"
					viewBox="0 0 24 24"
					fill="none"
					stroke="currentColor"
					stroke-width="2"
					stroke-linecap="round"
					stroke-linejoin="round"
					aria-hidden="true"
				>
					<path d="M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9Z" />
				</svg>
			{/if}
		</button>
	</div>
</header>
