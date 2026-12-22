<script lang="ts">
	import type { Attachment } from 'svelte/attachments';
	import type { AdminConsoleStore } from '../state/console.svelte';
	import type { AuditEntryDto } from '../types/admin';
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
				return 'badge-sky';
			case 'APPROVED':
				return 'badge-emerald';
			case 'SESSION':
				return 'badge-teal';
			case 'AUTO':
				return 'badge-amber';
			case 'REJECTED':
				return 'badge-rose';
			case 'BLOCKED':
				return 'badge-rose-solid';
			default:
				return 'badge-neutral';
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

<div class="audit-terminal">
	<div class="audit-toolbar">
		<div class="flex flex-wrap items-center gap-2">
			<strong class="text-xs">Live Audit Trail</strong>
			<input
				id="audit-search"
				type="search"
				class="input"
				placeholder="Filter tool, workspace, code..."
				aria-label="Search audit log"
				bind:value={store.auditSearch}
			/>
		</div>
		<div class="flex items-center gap-1.5">
			<button
				id="btn-audit-autoscroll"
				type="button"
				class={store.auditAutoScroll ? 'btn btn-xs btn-teal' : 'btn btn-xs'}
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
				class="btn btn-xs"
				onclick={() => store.exportAuditJsonl()}
			>
				Export JSONL
			</button>
			<button
				id="btn-audit-clear"
				type="button"
				class="btn btn-xs"
				onclick={() => store.clearAuditView()}
			>
				Clear
			</button>
		</div>
	</div>

	<div class="border-b border-zinc-800 bg-zinc-900/65 px-2.5 py-1.5">
		<div id="audit-filter-pills" class="filter-pills" role="group" aria-label="Audit status filter">
			{#each AUDIT_STATUSES as status (status.id)}
				<button
					type="button"
					class={store.auditFilter === status.id ? 'filter-pill active' : 'filter-pill'}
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
		class="audit-list"
		{@attach autoScrollTop(store.auditAutoScroll, filteredLogs[0]?.id ?? '')}
		onscroll={handleScroll}
	>
		{#each filteredLogs as entry (entry.id)}
			{const isExpanded = $derived(Boolean(store.expandedAuditIds[entry.id]))}
			<div class="audit-row">
				<button
					type="button"
					class="audit-row-main"
					aria-expanded={isExpanded ? 'true' : 'false'}
					onclick={() => store.toggleAuditExpanded(entry.id)}
				>
					<span class="text-zinc-500">{formatTimeShort(entry.timestampUtc)}</span>
					<span class={`badge ${decisionBadgeClass(entry.decision)}`}>{entry.decision}</span>
					<span class="truncate text-teal-400">[{entry.workspace}]</span>
					<span class="audit-tool-col truncate text-zinc-400">{entry.tool}</span>
					<span class="truncate">{entry.summary}</span>
					<span class="text-right text-zinc-500">{entry.durationMs}ms</span>
				</button>
				{#if isExpanded}
					<div class="audit-detail">{formatAuditDetails(entry)}</div>
				{/if}
			</div>
		{/each}
	</div>
</div>
