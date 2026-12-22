<script lang="ts">
	import { onMount } from 'svelte';
	import { AdminConsoleStore } from './lib/state/console.svelte';
	import { canApproveForSession } from './lib/utils/format';
	import TopHeader from './lib/components/TopHeader.svelte';
	import StatusBanners from './lib/components/StatusBanners.svelte';
	import ApprovalQueue from './lib/components/ApprovalQueue.svelte';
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
			? `Guardrail: sdlc-guardrails.mjs (${store.state.host.sdlcGuardrailStatus || 'Unknown'})`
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
</script>

<svelte:window onkeydown={handleGlobalKeydown} />

<div id="app-shell">
	<TopHeader {store} />
	<StatusBanners {store} />

	<nav class="nav-bar" aria-label="Primary Tabs">
		<div class="nav-tabs" role="tablist">
			<button
				id="tab-btn-console"
				type="button"
				class="nav-tab"
				role="tab"
				aria-selected={store.activeTab === 'console' ? 'true' : 'false'}
				aria-controls="panel-console"
				onclick={() => store.switchTab('console')}
			>
				<span>Live Console</span>
				{#if store.pendingCount > 0}
					<span id="nav-pending-badge" class="badge badge-amber tabular">{store.pendingCount}</span>
				{/if}
				{#if store.activeProcessCount > 0}
					<span id="nav-proc-dot" class="dot dot-teal"></span>
				{/if}
			</button>
			<button
				id="tab-btn-workspaces"
				type="button"
				class="nav-tab"
				role="tab"
				aria-selected={store.activeTab === 'workspaces' ? 'true' : 'false'}
				aria-controls="panel-workspaces"
				onclick={() => store.switchTab('workspaces')}
			>
				<span>Workspaces &amp; Security</span>
				<span id="nav-ws-badge" class="badge badge-neutral tabular">{workspacesBadgeText}</span>
			</button>
		</div>

		<div class="flex items-center gap-2">
			<button
				id="btn-sync"
				type="button"
				class="btn btn-xs"
				aria-label="Sync state"
				disabled={store.isBusy('sync-snapshot')}
				onclick={() => store.syncSnapshot()}
			>
				Sync
			</button>
		</div>
	</nav>

	{#snippet panelError(error: unknown, reset: () => void)}
		<div class="card" style="padding:14px;">
			<div class="section-hdr mb-2">
				<span class="badge badge-rose">RENDER ERROR</span>
				<button type="button" class="btn btn-xs" onclick={reset}>Retry</button>
			</div>
			<div class="hint-text mono">
				{error instanceof Error ? error.message : 'Unexpected panel render error.'}
			</div>
		</div>
	{/snippet}

	<main class="main-viewport">
		<div
			id="panel-console"
			class="tab-panel"
			role="tabpanel"
			aria-labelledby="tab-btn-console"
			hidden={store.activeTab !== 'console'}
		>
			<div class="console-grid">
				<svelte:boundary failed={panelError} onerror={handlePanelError}>
					<ApprovalQueue {store} />
				</svelte:boundary>
				<div class="col-right">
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
			class="tab-panel"
			role="tabpanel"
			aria-labelledby="tab-btn-workspaces"
			hidden={store.activeTab !== 'workspaces'}
		>
			<div class="ws-scroll">
				<svelte:boundary failed={panelError} onerror={handlePanelError}>
					<WorkspacesPanel {store} />
				</svelte:boundary>
				<svelte:boundary failed={panelError} onerror={handlePanelError}>
					<CredentialsPanel {store} />
				</svelte:boundary>
			</div>
		</div>
	</main>

	<footer class="bottom-bar">
		<div class="bottom-group">
			<span id="status-admin-port">Admin :{adminPort} (Localhost-Only &middot; CSRF Protected)</span>
			<span>&middot;</span>
			<span id="status-guardrail">{guardrailText}</span>
			<span>&middot;</span>
			<span id="status-ws-count" class="tabular">{wsFooterText}</span>
			<span>&middot;</span>
			<span id="status-audit-count" class="tabular">{auditFooterText}</span>
		</div>
		<div class="bottom-group">
			{#if store.activeProcessCount > 0}
				<span id="status-active-proc" class="mono status-active">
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

<div id="toast-stack" class="toast-stack" aria-live="polite">
	{#each store.toasts as t (t.id)}
		<div class="toast-item">
			<span
				class={`badge ${t.tone === 'error' ? 'badge-rose' : t.tone === 'warn' ? 'badge-amber' : 'badge-teal'}`}
			>
				{t.tone === 'error' ? 'ERROR' : t.tone === 'warn' ? 'NOTICE' : 'OK'}
			</span>
			<span>{t.message}</span>
		</div>
	{/each}
</div>
