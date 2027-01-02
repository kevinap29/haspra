<script lang="ts">
	import { onMount } from 'svelte';
	import { AdminConsoleStore } from './lib/state/console.svelte';
	import { canApproveForSession } from './lib/utils/format';
	import {
		BADGE_AMBER,
		BADGE_NEUTRAL,
		BADGE_ROSE,
		BADGE_TEAL,
		BTN_XS,
		CARD_SURFACE,
		DOT_TEAL,
		HINT_TEXT,
		SECTION_HDR
	} from './lib/ui/styles';
	import TopHeader from './lib/components/TopHeader.svelte';
	import StatusBanners from './lib/components/StatusBanners.svelte';
	import ApprovalQueue from './lib/components/ApprovalQueue.svelte';
	import TokenSavingsCard from './lib/components/TokenSavingsCard.svelte';
	import ActiveProcesses from './lib/components/ActiveProcesses.svelte';
	import AuditTerminal from './lib/components/AuditTerminal.svelte';
	import WorkspacesPanel from './lib/components/WorkspacesPanel.svelte';
	import CredentialsPanel from './lib/components/CredentialsPanel.svelte';
	import SessionRulesDrawer from './lib/components/SessionRulesDrawer.svelte';
	import WorkspaceModal from './lib/components/dialogs/WorkspaceModal.svelte';
	import SdlcBundleModal from './lib/components/dialogs/SdlcBundleModal.svelte';
	import RevokeConfirmModal from './lib/components/dialogs/RevokeConfirmModal.svelte';
	import SecretRevealModal from './lib/components/dialogs/SecretRevealModal.svelte';
	import GeminiSkillModal from './lib/components/dialogs/GeminiSkillModal.svelte';

	const store = new AdminConsoleStore();

	let enabledWsCount = $derived(
		(store.state?.workspaces ?? []).filter((w) => w.enabled).length
	);
	let workspacesBadgeText = $derived(store.state ? `${enabledWsCount} active` : '...');
	let wsFooterText = $derived(
		!store.state
			? '... Workspaces Enabled'
			: enabledWsCount === 1
				? '1 Workspace Enabled'
				: `${enabledWsCount} Workspaces Enabled`
	);
	let auditCount = $derived(store.state?.auditLogs?.length ?? 0);
	let auditFooterText = $derived(store.state ? `${auditCount} Audit Events` : '... Audit Events');
	let adminPort = $derived(store.state?.host?.adminPort ?? 5101);
	let guardrailText = $derived(
		store.state?.host
			? store.state.host.sdlcGuardrailStatus === 'BuiltIn'
				? 'Guardrail: Native C# (BuiltIn)'
				: store.state.host.sdlcGuardrailStatus === 'SilentSkip'
					? 'Guardrail: SilentSkip (Core Gate 1-5)'
					: `Guardrail: sdlc-guardrails.mjs (${store.state.host.sdlcGuardrailStatus || 'Unknown'})`
			: 'Guardrail: Loading...'
	);

	onMount(() => {
		const csrfMeta = document.querySelector('meta[name="haspra-csrf"]');
		const csrfToken = csrfMeta?.getAttribute('content') ?? '';
		return store.init(csrfToken);
	});

	$effect(() => {
		document.title = store.documentTitle;
	});

	function handlePanelError(error: unknown): void {
		console.error('[Haspra] Panel render error:', error);
	}

	function handleGlobalKeydown(e: KeyboardEvent): void {
		if (e.repeat || e.ctrlKey || e.metaKey || e.altKey) return;
		const active = document.activeElement as HTMLElement | null;
		const tag = active?.tagName ?? '';
		if (
			tag === 'INPUT' ||
			tag === 'TEXTAREA' ||
			tag === 'SELECT' ||
			Boolean(active?.isContentEditable)
		) {
			return;
		}
		if (document.querySelector('dialog[open]')) return;
		if (store.sessionDrawerOpen) return;
		if (store.activeTab !== 'console') return;

		const list = store.state?.pendingApprovals ?? [];
		if (list.length === 0) return;

		const top = list[0];
		const draft = store.approvalDrafts[top.id];
		const k = e.key.toUpperCase();
		if (k === 'A') {
			e.preventDefault();
			void store.resolveApproval(top.id, 'once', null, '');
		} else if (k === 'S' && canApproveForSession(top)) {
			e.preventDefault();
			const validScopes = top.sessionScopeOptions.map((o) => o.scope);
			const chosenScope =
				draft?.scope && validScopes.includes(draft.scope) ? draft.scope : validScopes[0];
			void store.resolveApproval(top.id, 'session', chosenScope, '');
		} else if (k === 'R') {
			e.preventDefault();
			void store.resolveApproval(top.id, 'reject', null, draft?.reason ?? '');
		}
	}

	const NAV_TAB_BASE =
		'inline-flex cursor-pointer items-center gap-[7px] border-0 border-b-2 bg-transparent px-2 py-2 text-xs font-semibold transition-colors sm:px-3 sm:py-0';
	const NAV_TAB_ACTIVE = 'border-teal-500 text-teal-600 dark:text-teal-400';
	const NAV_TAB_IDLE =
		'border-transparent text-slate-600 hover:text-slate-900 dark:text-zinc-400 dark:hover:text-zinc-100';
</script>

<svelte:window onkeydown={handleGlobalKeydown} />

<div
	id="app-shell"
	class="flex min-h-screen max-w-full min-w-0 flex-col lg:h-screen lg:overflow-hidden"
>
	<TopHeader {store} />
	<StatusBanners {store} />

	<nav
		class="flex min-h-10 shrink-0 flex-wrap items-center justify-between gap-x-2 gap-y-1 border-b border-slate-200 bg-white px-3 py-1 sm:h-10 sm:flex-nowrap sm:gap-3 sm:px-4 sm:py-0 dark:border-zinc-800 dark:bg-obsidian-surface"
		aria-label="Primary Tabs"
	>
		<div class="flex min-w-0 max-w-full flex-wrap items-stretch gap-1 sm:h-full sm:flex-nowrap" role="tablist">
			<button
				id="tab-btn-console"
				type="button"
				class="{NAV_TAB_BASE} {store.activeTab === 'console' ? NAV_TAB_ACTIVE : NAV_TAB_IDLE}"
				role="tab"
				aria-selected={store.activeTab === 'console' ? 'true' : 'false'}
				aria-controls="panel-console"
				onclick={() => store.switchTab('console')}
			>
				<span>Live Console</span>
				{#if store.pendingCount > 0}
					<span id="nav-pending-badge" class="{BADGE_AMBER} tabular-nums">{store.pendingCount}</span>
				{/if}
				{#if store.activeProcessCount > 0}
					<span id="nav-proc-dot" class={DOT_TEAL}></span>
				{/if}
			</button>
			<button
				id="tab-btn-workspaces"
				type="button"
				class="{NAV_TAB_BASE} {store.activeTab === 'workspaces' ? NAV_TAB_ACTIVE : NAV_TAB_IDLE}"
				role="tab"
				aria-selected={store.activeTab === 'workspaces' ? 'true' : 'false'}
				aria-controls="panel-workspaces"
				onclick={() => store.switchTab('workspaces')}
			>
				<span>Workspaces &amp; Security</span>
				<span id="nav-ws-badge" class="{BADGE_NEUTRAL} tabular-nums">{workspacesBadgeText}</span>
			</button>
		</div>

		<div class="flex items-center gap-2">
			<button
				id="btn-sync"
				type="button"
				class={BTN_XS}
				aria-label="Sync state"
				disabled={store.isBusy('sync-snapshot')}
				onclick={() => store.syncSnapshot()}
			>
				Sync
			</button>
		</div>
	</nav>

	{#snippet panelError(error: unknown, reset: () => void)}
		<div class="{CARD_SURFACE} p-3.5">
			<div class="{SECTION_HDR} mb-2">
				<span class={BADGE_ROSE}>RENDER ERROR</span>
				<button type="button" class={BTN_XS} onclick={reset}>Retry</button>
			</div>
			<div class="{HINT_TEXT} font-mono tabular-nums">
				{error instanceof Error ? error.message : 'Unexpected panel render error.'}
			</div>
		</div>
	{/snippet}

	<main class="flex min-h-0 min-w-0 flex-1 flex-col px-3 py-2.5 lg:overflow-hidden lg:px-4 lg:py-3.5">
		<div
			id="panel-console"
			class="flex min-h-0 min-w-0 flex-1 flex-col"
			role="tabpanel"
			aria-labelledby="tab-btn-console"
			hidden={store.activeTab !== 'console'}
		>
			<div class="grid min-h-0 min-w-0 flex-1 grid-cols-1 gap-4 lg:overflow-y-auto xl:grid-cols-[7fr_5fr] xl:overflow-visible [&>*]:min-w-0">
				<svelte:boundary failed={panelError} onerror={handlePanelError}>
					<ApprovalQueue {store} />
				</svelte:boundary>
				<div class="flex min-h-0 min-w-0 flex-col gap-3 xl:overflow-hidden">
					<svelte:boundary failed={panelError} onerror={handlePanelError}>
						<TokenSavingsCard {store} />
					</svelte:boundary>
					<svelte:boundary failed={panelError} onerror={handlePanelError}>
						<ActiveProcesses {store} />
					</svelte:boundary>
					<svelte:boundary failed={panelError} onerror={handlePanelError}>
						<AuditTerminal {store} />
					</svelte:boundary>
				</div>
			</div>
		</div>

		<div
			id="panel-workspaces"
			class="flex min-h-0 min-w-0 flex-1 flex-col"
			role="tabpanel"
			aria-labelledby="tab-btn-workspaces"
			hidden={store.activeTab !== 'workspaces'}
		>
			<div class="flex min-h-0 min-w-0 flex-1 flex-col gap-4 overflow-y-auto pr-1 pb-3 [&>*]:min-w-0 [&>*]:shrink-0">
				<svelte:boundary failed={panelError} onerror={handlePanelError}>
					<WorkspacesPanel {store} />
				</svelte:boundary>
				<svelte:boundary failed={panelError} onerror={handlePanelError}>
					<CredentialsPanel {store} />
				</svelte:boundary>
			</div>
		</div>
	</main>

	<footer
		class="flex min-h-[38px] shrink-0 flex-wrap items-center justify-between gap-x-4 gap-y-1.5 border-t border-slate-200 bg-white px-3 py-2 text-[11px] text-slate-500 sm:px-4 dark:border-zinc-800 dark:bg-obsidian-surface dark:text-zinc-500"
	>
		<div class="flex min-w-0 flex-wrap items-center gap-x-2.5 gap-y-1 [&>span]:min-[481px]:whitespace-nowrap">
			<span id="status-admin-port">Admin :{adminPort} (Localhost-Only &middot; CSRF Protected)</span>
			<span>&middot;</span>
			<span id="status-guardrail">{guardrailText}</span>
			<span>&middot;</span>
			<span id="status-ws-count" class="tabular-nums">{wsFooterText}</span>
			<span>&middot;</span>
			<span id="status-audit-count" class="tabular-nums">{auditFooterText}</span>
		</div>
		<div class="flex min-w-0 flex-wrap items-center gap-x-2.5 gap-y-1 [&>span]:min-[481px]:whitespace-nowrap">
			{#if store.activeProcessCount > 0}
				<span id="status-active-proc" class="font-mono tabular-nums text-teal-700 dark:text-teal-400">
					Running CLI: {store.activeProcessCount}
				</span>
			{/if}
			<span id="status-sse" class={store.sseStatusClass}>{store.sseStatusText}</span>
		</div>
	</footer>
</div>

<WorkspaceModal {store} />
<SdlcBundleModal {store} />
<RevokeConfirmModal {store} />
<SecretRevealModal {store} />
<GeminiSkillModal {store} />
<SessionRulesDrawer {store} />

<div
	id="toast-stack"
	class="pointer-events-none fixed right-3 bottom-4 left-3 z-60 flex flex-col gap-2 sm:right-4 sm:bottom-12 sm:left-auto sm:max-w-[380px]"
	aria-live="polite"
>
	{#each store.toasts as t (t.id)}
		<div
			class="pointer-events-auto flex items-start gap-2 rounded-lg border border-slate-300 bg-white px-3 py-[9px] text-xs shadow-[0_4px_16px_rgba(15,23,42,0.08)] dark:border-zinc-700 dark:bg-obsidian-surface dark:shadow-[0_8px_24px_rgba(0,0,0,0.45)]"
		>
			<span class={t.tone === 'error' ? BADGE_ROSE : t.tone === 'warn' ? BADGE_AMBER : BADGE_TEAL}>
				{t.tone === 'error' ? 'ERROR' : t.tone === 'warn' ? 'NOTICE' : 'OK'}
			</span>
			<span>{t.message}</span>
		</div>
	{/each}
</div>
