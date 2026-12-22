<script lang="ts">
	import type { AdminConsoleStore } from '../state/console.svelte';

	let { store }: { store: AdminConsoleStore } = $props();

	let host = $derived(store.state?.host);
	let mode = $derived(store.state?.mode);
	let pendingCount = $derived(store.pendingCount);
	let procCount = $derived(store.activeProcessCount);
	let sessionRulesCount = $derived(store.state?.sessionRules?.length ?? 0);

	let osLabel = $derived(host ? `${host.version || '-'} \u00B7 ${host.osRid || '-'}` : '-');

	let mcpPill = $derived.by(() => {
		if (!store.state) {
			return { dotClass: 'dot dot-amber', text: 'MCP \u2022 Connecting...' };
		}
		const mcpPort = host?.mcpPort ?? 5100;
		if (mode?.isPaused) {
			return { dotClass: 'dot dot-rose', text: `MCP :${mcpPort} \u2022 PAUSED` };
		}
		if (procCount > 0) {
			return { dotClass: 'dot dot-teal', text: `MCP :${mcpPort} \u2022 Executing (${procCount})` };
		}
		if (pendingCount > 0) {
			return { dotClass: 'dot dot-amber', text: `MCP :${mcpPort} \u2022 ${pendingCount} Pending` };
		}
		return { dotClass: 'dot dot-emerald', text: `MCP :${mcpPort} \u2022 Ready` };
	});

	let autoMode = $derived(mode?.autoApproveMode ?? 'off');
	let isPaused = $derived(Boolean(mode?.isPaused));
</script>

<header class="top-header">
	<div class="hdr-left">
		<div class="brand-group">
			<svg
				class="brand-logo"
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
			<span class="brand-title">Haspra</span>
		</div>
		<span id="hdr-os-pill" class="pill mono">{osLabel}</span>
		<span id="hdr-mcp-pill" class="pill mono">
			<span id="hdr-mcp-dot" class={mcpPill.dotClass}></span>
			<span id="hdr-mcp-text">{mcpPill.text}</span>
		</span>
	</div>

	<div class="hdr-right">
		<div class="seg-group" role="group" aria-label="Auto-Approve Mode">
			<span class="seg-label">Auto-Approve:</span>
			<button
				id="auto-off"
				type="button"
				class={autoMode === 'off' ? 'seg-btn active-off' : 'seg-btn'}
				title="All mutating/CLI actions require manual approval"
				disabled={store.isBusy('auto-approve')}
				onclick={() => store.setAutoApprove('off')}
			>
				OFF
			</button>
			<button
				id="auto-safe"
				type="button"
				class={autoMode === 'safe' ? 'seg-btn active-safe' : 'seg-btn'}
				title="Auto-approve edit/create/overwrite and standard checks; delete and non-standard CLI stay manual"
				disabled={store.isBusy('auto-approve')}
				onclick={() => store.setAutoApprove('safe')}
			>
				Safe
			</button>
			<button
				id="auto-full"
				type="button"
				class={autoMode === 'full' ? 'seg-btn active-full' : 'seg-btn'}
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
			class="btn"
			onclick={() => {
				store.sessionDrawerOpen = true;
			}}
		>
			<span>Session Rules (<span id="session-rules-count" class="tabular">{store.state ? sessionRulesCount : '...'}</span>)</span>
		</button>

		<button
			id="btn-pause"
			type="button"
			class={isPaused ? 'btn btn-paused-active' : 'btn btn-rose-outline'}
			disabled={!store.state || store.isBusy('pause')}
			onclick={() => store.togglePause()}
		>
			{isPaused ? 'PAUSED \u2014 Click to Resume' : 'Pause All Calls'}
		</button>

		<button
			id="btn-notify"
			type="button"
			class={store.notifications.isActive ? 'btn btn-teal' : 'btn'}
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
			class="btn btn-icon"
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
