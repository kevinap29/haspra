<script lang="ts">
	import type { Attachment } from 'svelte/attachments';
	import type { AdminConsoleStore } from '../state/console.svelte';
	import {
		BADGE_AMBER,
		BADGE_NEUTRAL,
		BADGE_TEAL,
		BTN_ROSE_OUTLINE,
		BTN_XS_ICON,
		CARD_SURFACE,
		DLG_FTR,
		DLG_HDR,
		EMPTY_STATE,
		HINT_TEXT,
		PILL_BASE
	} from '../ui/styles';
	import { formatRemainingTtl } from '../utils/format';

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
		class="fixed inset-0 z-40 flex justify-end bg-black/55"
		onclick={(e) => {
			if (e.target === e.currentTarget) closeDrawer();
		}}
	>
		<div
			id="session-drawer"
			class="flex h-full w-[min(440px,100vw)] flex-col border-l border-slate-300 bg-white shadow-[0_4px_16px_rgba(15,23,42,0.08)] dark:border-zinc-700 dark:bg-obsidian-surface dark:shadow-[0_8px_24px_rgba(0,0,0,0.45)]"
			role="dialog"
			aria-modal="true"
			aria-label="Session Rules"
			{@attach focusTrapDrawer}
		>
			<div class={DLG_HDR}>
				<span>Active Session Rules (In-Memory)</span>
				<button
					id="btn-close-drawer"
					type="button"
					class={BTN_XS_ICON}
					aria-label="Close session rules drawer"
					onclick={closeDrawer}
				>
					&times;
				</button>
			</div>

			<div
				class="border-b border-slate-200 px-4 py-2.5 text-xs text-slate-600 dark:border-zinc-800 dark:text-zinc-400"
			>
				These rules exist only in memory, auto-expire after their TTL, and are cleared automatically
				on restart or whenever the Loop Breaker trips. Workspaces set to
				<strong class="font-semibold">AlwaysAsk</strong> always bypass session rules.
			</div>

			<div class="min-h-0 flex-1 overflow-y-auto px-4 py-3">
				{#if rules.length === 0}
					<div id="session-rules-empty" class={EMPTY_STATE}>
						<div>
							No active session rules. Use <strong>Approve for Session</strong> on an approval card to
							create one.
						</div>
					</div>
				{:else}
					<div id="session-rules-list" class="flex flex-col gap-2">
						{#each rules as rule (rule.id)}
							{const ttlText = $derived(formatRemainingTtl(rule.expiresUtc, store.nowMs))}
							<div class="{CARD_SURFACE} flex items-start justify-between gap-2 px-3 py-2.5">
								<div class="flex min-w-0 flex-col gap-1">
									<div class="flex flex-wrap items-center gap-1.5">
										<span class="{BADGE_TEAL} font-mono">{rule.tool}</span>
										<span class="{PILL_BASE} font-mono">{rule.workspace}</span>
										<span class="{BADGE_NEUTRAL} tabular-nums">Hit: {rule.hitCount}x</span>
										{#if ttlText}
											<span class="{BADGE_AMBER} font-mono tabular-nums" title={rule.expiresUtc ?? ''}>
												{ttlText}
											</span>
										{/if}
									</div>
									<div class="break-all font-mono text-xs">{rule.pattern}</div>
									<div class={HINT_TEXT}>{rule.label}</div>
								</div>
								<button
									type="button"
									class={BTN_XS_ICON}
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

			<div class="{DLG_FTR} justify-between">
				<span class={HINT_TEXT}>Evaluated at Gate 3 (Safe &amp; TTL-Bounded)</span>
				<button
					id="btn-reset-session-rules"
					type="button"
					class={BTN_ROSE_OUTLINE}
					disabled={rules.length === 0 || store.isBusy('reset-rules')}
					onclick={() => store.resetSessionRules()}
				>
					Reset All Session Rules
				</button>
			</div>
		</div>
	</div>
{/if}
