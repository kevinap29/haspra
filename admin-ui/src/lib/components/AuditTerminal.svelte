<script lang="ts">
	import type { Attachment } from 'svelte/attachments';
	import type { AdminConsoleStore } from '../state/console.svelte';
	import type { AuditEntryDto } from '../types/admin';
	import {
		BADGE_AMBER,
		BADGE_EMERALD,
		BADGE_NEUTRAL,
		BADGE_ROSE,
		BADGE_ROSE_SOLID,
		BADGE_SKY,
		BADGE_TEAL,
		BTN_XS,
		BTN_XS_TEAL
	} from '../ui/styles';
	import { formatTimeShort } from '../utils/format';

	let { store }: { store: AdminConsoleStore } = $props();

	const AUDIT_STATUSES = [
		{ id: 'ALL', label: 'All' },
		{ id: 'ALLOWED', label: 'Allowed' },
		{ id: 'APPROVED', label: 'Approved' },
		{ id: 'SESSION', label: 'Session' },
		{ id: 'AUTO', label: 'Auto' },
		{ id: 'REJECTED', label: 'Rejected' },
		{ id: 'BLOCKED', label: 'Blocked' }
	] as const;

	function decisionBadgeClass(decision: string): string {
		switch (decision) {
			case 'ALLOWED':
				return BADGE_SKY;
			case 'APPROVED':
				return BADGE_EMERALD;
			case 'SESSION':
				return BADGE_TEAL;
			case 'AUTO':
				return BADGE_AMBER;
			case 'REJECTED':
				return BADGE_ROSE;
			case 'BLOCKED':
				return BADGE_ROSE_SOLID;
			default:
				return BADGE_NEUTRAL;
		}
	}

	function formatAuditDetails(entry: AuditEntryDto): string {
		const det = entry.details;
		const payload = {
			requestId: entry.requestId,
			gate: entry.gate,
			errorCode: entry.errorCode,
			decisionReason: det ? det.decisionReason : null,
			touchedFiles: det && det.touchedFiles ? det.touchedFiles : undefined,
			command: det && det.command ? det.command : undefined,
			outputCap:
				det && det.outputBytes != null
					? det.outputCapBytes != null
						? `${det.outputBytes} B / ${det.outputCapBytes} B cap`
						: `${det.outputBytes} B`
					: undefined,
			spillId: det && det.spillId ? det.spillId : undefined,
			rejectReason: det && det.rejectReason ? det.rejectReason : undefined
		};
		return JSON.stringify(payload, null, 2);
	}

	let filteredLogs = $derived.by(() => {
		const logs = store.state?.auditLogs ?? [];
		const q = store.auditSearch.trim().toLowerCase();
		return logs.filter((entry) => {
			if (
				store.auditClearedAtMs &&
				new Date(entry.timestampUtc).getTime() <= store.auditClearedAtMs
			) {
				return false;
			}
			if (store.auditFilter !== 'ALL' && entry.decision !== store.auditFilter) {
				return false;
			}
			if (!q) return true;
			const hay = [
				entry.tool,
				entry.workspace,
				entry.decision,
				entry.errorCode || '',
				entry.summary,
				entry.details?.decisionReason || ''
			]
				.join(' ')
				.toLowerCase();
			return hay.includes(q);
		});
	});

	function autoScrollTop(enabled: boolean, _headId: string): Attachment<HTMLElement> {
		return (node) => {
			if (enabled) {
				node.scrollTop = 0;
			}
		};
	}

	function handleScroll(e: Event): void {
		const el = e.currentTarget as HTMLElement;
		if (el.scrollTop > 24 && store.auditAutoScroll) {
			store.auditAutoScroll = false;
		}
	}
</script>

<div
	class="flex min-h-80 max-w-full min-w-0 flex-1 flex-col overflow-hidden rounded-[10px] border border-slate-300 bg-obsidian-canvas text-zinc-200 dark:border-zinc-700"
>
	<div
		class="flex flex-wrap items-center justify-between gap-2 border-b border-zinc-800 bg-obsidian-surface/85 px-2.5 py-2"
	>
		<div class="flex w-full min-w-0 max-w-full flex-wrap items-center gap-2 sm:w-auto sm:flex-1">
			<strong class="text-xs text-zinc-100">Live Audit Trail</strong>
			<input
				id="audit-search"
				type="search"
				class="w-full min-w-0 max-w-full flex-[1_1_140px] rounded-md border border-zinc-700 bg-obsidian-canvas px-[9px] py-[5px] text-xs text-zinc-100 placeholder:text-zinc-500 sm:w-auto"
				placeholder="Filter tool, workspace, code..."
				aria-label="Search audit log"
				bind:value={store.auditSearch}
			/>
		</div>
		<div class="flex w-full min-w-0 max-w-full flex-wrap items-center gap-1.5 sm:w-auto">
			<button
				id="btn-audit-autoscroll"
				type="button"
				class={store.auditAutoScroll ? BTN_XS_TEAL : BTN_XS}
				aria-pressed={store.auditAutoScroll ? 'true' : 'false'}
				onclick={() => {
					store.auditAutoScroll = !store.auditAutoScroll;
				}}
			>
				Auto-Scroll: {store.auditAutoScroll ? 'ON' : 'OFF'}
			</button>
			<button
				id="btn-audit-export"
				type="button"
				class={BTN_XS}
				onclick={() => store.exportAuditJsonl()}
			>
				Export JSONL
			</button>
			<button
				id="btn-audit-clear"
				type="button"
				class={BTN_XS}
				onclick={() => store.clearAuditView()}
			>
				Clear
			</button>
		</div>
	</div>

	<div class="border-b border-zinc-800 bg-obsidian-surface/65 px-2.5 py-1.5">
		<div id="audit-filter-pills" class="flex flex-wrap gap-1" role="group" aria-label="Audit status filter">
			{#each AUDIT_STATUSES as status (status.id)}
				<button
					type="button"
					class="cursor-pointer rounded-full border px-[7px] py-0.5 text-[10px] font-semibold transition-colors {store.auditFilter ===
					status.id
						? 'border-teal-500 bg-teal-500/20 text-teal-400'
						: 'border-zinc-700 bg-obsidian-surface text-zinc-400 hover:text-zinc-200'}"
					onclick={() => {
						store.auditFilter = status.id;
					}}
				>
					{status.label}
				</button>
			{/each}
		</div>
	</div>

	{#if store.state && filteredLogs.length === 0}
		<div id="audit-empty" class="p-6 text-center text-xs text-zinc-500">
			No audit entries match the current filter.
		</div>
	{/if}

	<div
		id="audit-list"
		class="min-h-0 flex-1 overflow-y-auto py-1 font-mono text-[11.5px]"
		{@attach autoScrollTop(store.auditAutoScroll, filteredLogs[0]?.id ?? '')}
		onscroll={handleScroll}
	>
		{#each filteredLogs as entry (entry.id)}
			{const isExpanded = $derived(Boolean(store.expandedAuditIds[entry.id]))}
			<div class="border-b border-obsidian-surface">
				<button
					type="button"
					class="grid w-full cursor-pointer grid-cols-[auto_auto_minmax(0,1fr)_auto] items-center gap-x-1.5 gap-y-1 border-0 bg-transparent px-2.5 py-[7px] text-left font-mono text-[11.5px] text-zinc-200 hover:bg-obsidian-elevated/60 sm:grid-cols-[74px_72px_72px_minmax(0,1fr)_48px] sm:gap-2 sm:py-[5px] lg:grid-cols-[82px_76px_84px_106px_1fr_54px]"
					aria-expanded={isExpanded ? 'true' : 'false'}
					onclick={() => store.toggleAuditExpanded(entry.id)}
				>
					<span class="col-start-1 row-start-1 text-zinc-500 sm:col-auto sm:row-auto">
						{formatTimeShort(entry.timestampUtc)}
					</span>
					<span class="{decisionBadgeClass(entry.decision)} col-start-2 row-start-1 sm:col-auto sm:row-auto">
						{entry.decision}
					</span>
					<span class="col-start-3 row-start-1 min-w-0 truncate text-teal-400 sm:col-auto sm:row-auto">
						[{entry.workspace}]
					</span>
					<span class="hidden truncate text-zinc-400 lg:inline">{entry.tool}</span>
					<span
						class="col-span-full row-start-2 break-words whitespace-normal text-zinc-300 sm:col-auto sm:row-auto sm:truncate sm:text-zinc-200"
					>
						{entry.summary}
					</span>
					<span
						class="col-start-4 row-start-1 whitespace-nowrap text-right text-zinc-500 sm:col-auto sm:row-auto"
					>
						{entry.durationMs}ms
					</span>
				</button>
				{#if isExpanded}
					<div
						class="border-t border-dashed border-zinc-800 bg-[#111114] px-3 py-2 text-[11px] break-words whitespace-pre-wrap text-zinc-300"
					>
						{formatAuditDetails(entry)}
					</div>
				{/if}
			</div>
		{/each}
	</div>
</div>
