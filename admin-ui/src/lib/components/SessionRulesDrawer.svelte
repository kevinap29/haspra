<script lang="ts">
	import type { Attachment } from 'svelte/attachments';
	import type { AdminConsoleStore } from '../state/console.svelte';

	let { store }: { store: AdminConsoleStore } = $props();

	let rules = $derived(store.state?.sessionRules ?? []);

	function getFocusableElements(container: HTMLElement): HTMLElement[] {
		const nodes = container.querySelectorAll<HTMLElement>(
			'button:not([disabled]), [href], input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])'
		);
		return Array.from(nodes).filter((node) => !node.hidden && !node.closest('[hidden]'));
	}

	function closeDrawer(): void {
		if (!store.sessionDrawerOpen) return;
		store.sessionDrawerOpen = false;
		const trigger = document.getElementById('btn-session-rules');
		if (trigger instanceof HTMLElement) {
			trigger.focus();
		}
	}

	const focusTrapDrawer: Attachment<HTMLElement> = (drawer) => {
		const closeBtn = drawer.querySelector<HTMLElement>('#btn-close-drawer');
		closeBtn?.focus();

		const onKeydown = (e: KeyboardEvent) => {
			if (e.key === 'Escape') {
				e.preventDefault();
				closeDrawer();
				return;
			}
			if (e.key !== 'Tab') return;
			const focusables = getFocusableElements(drawer);
			if (focusables.length === 0) {
				e.preventDefault();
				return;
			}
			const first = focusables[0];
			const last = focusables[focusables.length - 1];
			if (e.shiftKey) {
				if (document.activeElement === first || !drawer.contains(document.activeElement)) {
					e.preventDefault();
					last.focus();
				}
			} else if (document.activeElement === last || !drawer.contains(document.activeElement)) {
				e.preventDefault();
				first.focus();
			}
		};

		document.addEventListener('keydown', onKeydown);
		return () => {
			document.removeEventListener('keydown', onKeydown);
		};
	};
</script>

{#if store.sessionDrawerOpen}
	<!-- svelte-ignore a11y_click_events_have_key_events -->
	<!-- svelte-ignore a11y_no_static_element_interactions -->
	<div
		id="session-drawer-backdrop"
		class="drawer-backdrop"
		onclick={(e) => {
			if (e.target === e.currentTarget) closeDrawer();
		}}
	>
		<div
			id="session-drawer"
			class="drawer-panel"
			role="dialog"
			aria-modal="true"
			aria-label="Session Rules"
			{@attach focusTrapDrawer}
		>
			<div class="dlg-hdr">
				<span>Active Session Rules (In-Memory)</span>
				<button
					id="btn-close-drawer"
					type="button"
					class="btn btn-xs btn-icon"
					aria-label="Close session rules drawer"
					onclick={closeDrawer}
				>
					&times;
				</button>
			</div>

			<div
				class="px-4 py-2.5 text-xs"
				style="border-bottom:1px solid var(--border);color:var(--text-secondary);"
			>
				These rules exist only in memory for the current Haspra runtime session and are cleared
				automatically on restart.
			</div>

			<div class="min-h-0 flex-1 overflow-y-auto px-4 py-3">
				{#if rules.length === 0}
					<div id="session-rules-empty" class="empty-state">
						<div>
							No active session rules. Use <strong>Approve for Session</strong> on an approval card to
							create one.
						</div>
					</div>
				{:else}
					<div id="session-rules-list" class="flex flex-col gap-2">
						{#each rules as rule (rule.id)}
							<div
								class="card flex items-start justify-between gap-2"
								style="padding:10px 12px;"
							>
								<div class="flex min-w-0 flex-col gap-1">
									<div class="flex flex-wrap items-center gap-1.5">
										<span class="badge badge-teal mono">{rule.tool}</span>
										<span class="pill mono">{rule.workspace}</span>
										<span class="badge badge-neutral tabular">Hit: {rule.hitCount}x</span>
									</div>
									<div class="mono break-all text-xs">{rule.pattern}</div>
									<div class="hint-text">{rule.label}</div>
								</div>
								<button
									type="button"
									class="btn btn-xs btn-icon"
									aria-label={`Delete session rule ${rule.pattern}`}
									disabled={store.isBusy(`del-rule:${rule.id}`)}
									onclick={() => store.deleteSessionRule(rule.id)}
								>
									&times;
								</button>
							</div>
						{/each}
					</div>
				{/if}
			</div>

			<div class="dlg-ftr" style="justify-content:space-between;">
				<span class="hint-text">Evaluated at Gate 3</span>
				<button
					id="btn-reset-session-rules"
					type="button"
					class="btn btn-rose-outline"
					disabled={rules.length === 0 || store.isBusy('reset-rules')}
					onclick={() => store.resetSessionRules()}
				>
					Reset All Session Rules
				</button>
			</div>
		</div>
	</div>
{/if}
