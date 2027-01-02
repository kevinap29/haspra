<script lang="ts">
	import type { Attachment } from 'svelte/attachments';
	import type { AdminConsoleStore } from '../state/console.svelte';
	import type { PendingApprovalDto, PreparedEditFileDto } from '../types/admin';
	import {
		BADGE_AMBER,
		BADGE_EMERALD,
		BADGE_NEUTRAL,
		BADGE_ROSE,
		BADGE_ROSE_SOLID,
		BADGE_TEAL,
		BTN_EMERALD,
		BTN_ROSE,
		BTN_TEAL,
		BTN_XS,
		EMPTY_STATE,
		HINT_TEXT,
		INPUT_BASE,
		KBD_KEY,
		PILL_BASE,
		SECTION_HDR,
		SECTION_TITLE,
		SELECT_BASE,
		SKELETON_BOX,
		SKELETON_LINE
	} from '../ui/styles';
	import {
		canApproveForSession,
		formatCountdown,
		formatDiffLineText,
		formatHeartbeatText,
		getOAuthPayload
	} from '../utils/format';

	let { store }: { store: AdminConsoleStore } = $props();

	let openFilePickerApprovalId = $state<string | null>(null);
	let filePickerQuery = $state('');
	let rawFilePickerHighlightIdx = $state(0);

	let showSkeleton = $derived(!store.state || store.isBusy('sync-snapshot'));
	let approvals = $derived(store.state?.pendingApprovals ?? []);

	const focusPickerInput: Attachment<HTMLInputElement> = (node) => {
		const timer = setTimeout(() => node.focus(), 10);
		return () => clearTimeout(timer);
	};

	function toggleFilePicker(approvalId: string, activeIdx: number): void {
		if (openFilePickerApprovalId === approvalId) {
			openFilePickerApprovalId = null;
		} else {
			openFilePickerApprovalId = approvalId;
			filePickerQuery = '';
			rawFilePickerHighlightIdx = activeIdx;
		}
	}

	function selectPickerFile(approvalId: string, idx: number): void {
		store.setActiveFileIndex(approvalId, idx);
		openFilePickerApprovalId = null;
		filePickerQuery = '';
		rawFilePickerHighlightIdx = 0;
	}

	function scrollFilePickerOption(approvalId: string, listIdx: number): void {
		const el = document.getElementById(`file-opt-${approvalId}-${listIdx}`);
		el?.scrollIntoView({ block: 'nearest' });
	}

	function handleFilePickerKeydown(
		e: KeyboardEvent,
		approvalId: string,
		indexedFiles: Array<{ file: PreparedEditFileDto; idx: number }>,
		currentHighlight: number
	): void {
		if (e.key === 'Escape') {
			e.preventDefault();
			openFilePickerApprovalId = null;
			return;
		}
		if (indexedFiles.length === 0) return;
		if (e.key === 'ArrowDown') {
			e.preventDefault();
			rawFilePickerHighlightIdx = (currentHighlight + 1) % indexedFiles.length;
			scrollFilePickerOption(approvalId, rawFilePickerHighlightIdx);
		} else if (e.key === 'ArrowUp') {
			e.preventDefault();
			rawFilePickerHighlightIdx =
				(currentHighlight - 1 + indexedFiles.length) % indexedFiles.length;
			scrollFilePickerOption(approvalId, rawFilePickerHighlightIdx);
		} else if (e.key === 'Home') {
			e.preventDefault();
			rawFilePickerHighlightIdx = 0;
			scrollFilePickerOption(approvalId, 0);
		} else if (e.key === 'End') {
			e.preventDefault();
			rawFilePickerHighlightIdx = indexedFiles.length - 1;
			scrollFilePickerOption(approvalId, rawFilePickerHighlightIdx);
		} else if (e.key === 'Enter') {
			e.preventDefault();
			const target = indexedFiles[currentHighlight];
			if (target) {
				selectPickerFile(approvalId, target.idx);
			}
		}
	}

	function handleWindowKeydown(e: KeyboardEvent): void {
		if (e.key === 'Escape' && openFilePickerApprovalId !== null) {
			openFilePickerApprovalId = null;
		}
	}

	function handleWindowMousedown(e: MouseEvent): void {
		if (openFilePickerApprovalId === null) return;
		const target = e.target as HTMLElement | null;
		if (!target?.closest('[data-file-picker-root]')) {
			openFilePickerApprovalId = null;
		}
	}

	function opBadgeClass(op: string): string {
		if (op === 'DELETE') return BADGE_ROSE_SOLID;
		if (op === 'CREATE') return BADGE_EMERALD;
		if (op === 'OVERWRITE') return BADGE_AMBER;
		return BADGE_TEAL;
	}

	function diffRowClass(type: string): string {
		if (type === 'hunk') return 'bg-sky-900/45 text-sky-300';
		if (type === 'add') return 'border-l-[3px] border-l-emerald-500 bg-emerald-500/14 text-emerald-300';
		if (type === 'del') return 'border-l-[3px] border-l-rose-600 bg-rose-600/16 text-rose-300';
		return 'text-zinc-400';
	}

	function getSelectedScope(item: PendingApprovalDto): string {
		const validScopes = item.sessionScopeOptions.map((o) => o.scope);
		const draftScope = store.approvalDrafts[item.id]?.scope;
		if (draftScope && validScopes.includes(draftScope)) {
			return draftScope;
		}
		return validScopes[0] ?? '';
	}

	function getReason(item: PendingApprovalDto): string {
		return store.approvalDrafts[item.id]?.reason ?? '';
	}

	function copyActiveFileDiff(activeFile: PreparedEditFileDto): void {
		const diffTxt =
			Array.isArray(activeFile.diffLines) && activeFile.diffLines.length > 0
				? activeFile.diffLines.map((l) => formatDiffLineText(l)).join('\n')
				: '';
		const delTxt =
			Array.isArray(activeFile.deletePreviewLines) && activeFile.deletePreviewLines.length > 0
				? activeFile.deletePreviewLines.map((l, idx) => `${idx + 1}: ${l}`).join('\n')
				: '';
		const txt = activeFile.op === 'DELETE' ? delTxt || diffTxt : diffTxt || delTxt;
		void store.copyText(txt);
	}

	const DIFF_LN =
		'w-[42px] min-w-[42px] select-none border-r border-zinc-800 px-2 py-px text-right align-top font-mono tabular-nums text-zinc-500';
	const DIFF_CODE = 'px-2 py-px align-top whitespace-pre';
	const INSPECT_K = 'mt-1.5 font-medium text-zinc-400 first:mt-0 sm:mt-0';
	const INSPECT_V = 'break-all font-mono text-zinc-100';
</script>

<svelte:window onkeydown={handleWindowKeydown} onmousedown={handleWindowMousedown} />

<div
	class="flex min-h-0 min-w-0 flex-col gap-3 pr-0.5 pb-3 xl:overflow-y-auto [&>*]:shrink-0"
>
	<div class={SECTION_HDR}>
		<h2 class={SECTION_TITLE}>
			<span>Pending Approvals</span>
			<span id="queue-count-badge" class="{BADGE_AMBER} tabular-nums"
				>{store.state ? approvals.length : '...'}</span
			>
		</h2>
		<span class="{HINT_TEXT} hidden sm:inline">
			Shortcuts: <kbd class={KBD_KEY}>A</kbd> Once &middot; <kbd class={KBD_KEY}>S</kbd> Session
			&middot; <kbd class={KBD_KEY}>R</kbd> Reject (top card)
		</span>
	</div>

	{#if showSkeleton}
		<div id="approvals-skeleton" class={SKELETON_BOX}>
			<div class="{SKELETON_LINE} w-[42%]"></div>
			<div class="{SKELETON_LINE} h-12 w-[92%]"></div>
			<div class="{SKELETON_LINE} w-[60%]"></div>
		</div>
	{:else if approvals.length === 0}
		<div id="approvals-empty" class={EMPTY_STATE}>
			<svg
				width="24"
				height="24"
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
			<div>
				Queue is empty. Read-only tools run automatically; <code class="font-mono">apply_edits</code>,
				<code class="font-mono">run_checks</code>, and OAuth connection requests pause here for approval.
			</div>
		</div>
	{/if}

	<div id="approvals-list" class="flex flex-col gap-3">
		{#each approvals as item (item.id)}
			{const remainingMs = $derived(Math.max(0, new Date(item.expiresUtc).getTime() - store.nowMs))}
			{const totalMs = $derived((item.timeoutSeconds || 75) * 1000)}
			{const pct = $derived(Math.max(0, Math.min(100, (remainingMs / totalMs) * 100)))}
			{const secLeft = $derived(remainingMs / 1000)}
			{const barColorClass = $derived(
				secLeft < 10 ? 'bg-rose-600' : secLeft < 20 ? 'bg-amber-500' : 'bg-teal-500'
			)}
			{const oauthPayload = $derived(getOAuthPayload(item))}
			{const resolving = $derived(store.isBusy(`resolve:${item.id}`))}

			<article
				class="relative max-w-full min-w-0 shrink-0 overflow-hidden rounded-[10px] border border-slate-300 bg-white dark:border-zinc-700 dark:bg-obsidian-surface"
				data-approval-id={item.id}
			>
				<div class="h-[3px] w-full bg-slate-100 dark:bg-obsidian-elevated">
					<div
						class="h-full transition-[width,background-color] duration-250 ease-linear {barColorClass}"
						data-countdown-bar={item.id}
						style:width={`${pct.toFixed(1)}%`}
					></div>
				</div>

				<div
					class="flex flex-wrap items-start justify-between gap-2 border-b border-slate-200 px-3 py-2.5 sm:flex-nowrap sm:gap-2.5 sm:px-3.5 dark:border-zinc-800"
				>
					<div class="flex min-w-0 flex-wrap items-center gap-1.5">
						<span class="{BADGE_NEUTRAL} font-mono">{item.tool}</span>

						{#if item.tool === 'apply_edits' && item.editPayload}
							{const editFiles = $derived(item.editPayload.files ?? [])}
							{const domOp = $derived(item.editPayload.dominantOp || 'EDIT')}
							<span class={opBadgeClass(domOp)}>{domOp}</span>
							<span class="{PILL_BASE} font-mono">{item.workspace}</span>
							{#if item.branch}
								<span class="{PILL_BASE} font-mono">{item.branch}</span>
							{/if}
							<span class="{HINT_TEXT} font-mono tabular-nums">
								{editFiles.length} file(s) &middot; +{item.editPayload.totalAdditions || 0} / -{item
									.editPayload.totalDeletions || 0} lines
							</span>
							{#if item.editPayload.atomicPreCheckOk}
								<span class={BADGE_EMERALD}>Atomic Pre-Check OK (SHA-256)</span>
							{/if}
						{:else if item.tool === 'run_checks' && item.checkPayload}
							<span class="{PILL_BASE} font-mono">{item.workspace}</span>
							{#if item.branch}
								<span class="{PILL_BASE} font-mono">{item.branch}</span>
							{/if}
							<span
								class={BADGE_EMERALD}
								title={(item.checkPayload.guardrailRulesChecked ?? []).join('\n')}
							>
								{store.state?.host?.sdlcGuardrailStatus === 'BuiltIn'
									? `Guardrail (Native C#): ${item.checkPayload.guardrailStatus || 'PASS'}`
									: `sdlc-guardrails.mjs: ${item.checkPayload.guardrailStatus || 'PASS'}`}
							</span>
						{:else if item.tool === 'oauth_authorize'}
							<span class={BADGE_ROSE}>Manual Approval Required &mdash; Never Auto-Approved</span>
						{/if}

						{#if item.highRisk && item.tool !== 'oauth_authorize'}
							<span class={BADGE_ROSE}>{item.highRiskReason || 'High Risk'}</span>
						{/if}
					</div>

					<div class="shrink-0 text-left sm:text-right">
						<div
							class="font-mono text-sm font-bold tabular-nums {secLeft < 10
								? 'animate-pulse text-rose-600 dark:text-rose-400'
								: ''}"
							data-countdown-text={item.id}
						>
							{secLeft < 10
								? `${formatCountdown(remainingMs)} Auto-Rejecting...`
								: formatCountdown(remainingMs)}
						</div>
						<div class="font-mono text-[10px] text-slate-500 dark:text-zinc-500" data-heartbeat-text={item.id}>
							{formatHeartbeatText(item.lastHeartbeatUtc)}
						</div>
					</div>
				</div>

				{#if item.tool === 'apply_edits' && item.editPayload}
					{const files = $derived(item.editPayload.files ?? [])}
					{const antiSlopFindings = $derived(item.editPayload.antiSlopFindings ?? [])}
					{#if antiSlopFindings.length > 0}
						<div
							class={item.editPayload.hasAntiSlopDefects
								? 'border-t border-rose-600/35 bg-rose-50 px-3.5 py-2 text-xs text-rose-900 dark:border-rose-500/30 dark:bg-rose-950/25 dark:text-rose-200'
								: 'border-t border-amber-500/35 bg-amber-50 px-3.5 py-2 text-xs text-amber-900 dark:border-amber-500/30 dark:bg-amber-950/25 dark:text-amber-200'}
						>
							<div class="mb-1 flex flex-wrap items-center gap-1.5 font-medium">
								<span class={item.editPayload.hasAntiSlopDefects ? BADGE_ROSE : BADGE_AMBER}>
									{item.editPayload.hasAntiSlopDefects ? 'Anti-Slop Defect' : 'Anti-Slop Advisory'}
								</span>
								<span class="font-mono text-[11px] text-slate-600 dark:text-zinc-300">
									{antiSlopFindings.length} finding(s) detected before disk write
								</span>
							</div>
							<ul class="space-y-1 font-mono text-[11px]">
								{#each antiSlopFindings as finding, fIdx (`${finding.filePath}:${finding.lineNumber ?? 0}:${finding.rule}:${fIdx}`)}
									<li class="flex flex-wrap items-baseline gap-1.5 text-slate-800 dark:text-zinc-200">
										<span class={finding.severity === 'ERROR' ? BADGE_ROSE : BADGE_AMBER}>
											{finding.severity}
										</span>
										<span class="text-sky-700 dark:text-sky-300">{finding.rule}</span>
										<span class="text-slate-500 dark:text-zinc-400">
											{finding.filePath}{finding.lineNumber != null ? `:${finding.lineNumber}` : ''}
										</span>
										<span class="truncate text-slate-700 dark:text-zinc-300">{finding.snippet}</span>
									</li>
								{/each}
							</ul>
						</div>
					{/if}
					{#if files.length === 0}
						<div
							class="border-y border-zinc-800 bg-obsidian-canvas px-3.5 py-3 text-xs text-zinc-400"
						>
							<span>No file diff details provided.</span>
						</div>
					{:else}
						{const activeIdx = $derived(
							Math.max(0, Math.min(files.length - 1, store.activeFileIndexByApproval[item.id] ?? 0))
						)}
						{const activeFile = $derived(files[activeIdx])}
						{const metaPathText = $derived(
							`${activeFile.path || '-'} \u00B7 ${activeFile.encoding || 'UTF-8'} \u00B7 ${activeFile.lineEnding || '-'}`
						)}

						<div class="border-y border-zinc-800 bg-obsidian-canvas text-zinc-200">
							{#if files.length <= 5}
								<div
									class="flex max-w-full items-center gap-1 overflow-x-auto border-b border-zinc-800 bg-obsidian-surface/85 px-2.5 py-1.5"
								>
									{#each files as f, idx (f.path + ':' + idx)}
										<button
											type="button"
											class="inline-flex shrink-0 cursor-pointer items-center gap-1.5 rounded-[5px] border px-[9px] py-1 font-mono text-[11px] {idx ===
											activeIdx
												? 'border-zinc-700 bg-obsidian-elevated text-zinc-100'
												: 'border-transparent bg-transparent text-zinc-400 hover:text-zinc-200'}"
											onclick={() => store.setActiveFileIndex(item.id, idx)}
										>
											<span class={f.op === 'DELETE' ? BADGE_ROSE_SOLID : BADGE_TEAL}>
												{f.op || 'EDIT'}
											</span>
											<span>{f.path || '-'}</span>
										</button>
									{/each}
								</div>
							{:else}
								{const pickerOpen = $derived(openFilePickerApprovalId === item.id)}
								{const pickerQuery = $derived(filePickerQuery.trim().toLowerCase())}
								{const indexedFiles = $derived(
									files
										.map((file, idx) => ({ file, idx }))
										.filter(
											({ file }) =>
												!pickerQuery ||
												(file.path || '').toLowerCase().includes(pickerQuery) ||
												(file.op || 'EDIT').toLowerCase().includes(pickerQuery)
										)
								)}
								{const pickerHighlightIdx = $derived(
									indexedFiles.length === 0
										? 0
										: Math.min(rawFilePickerHighlightIdx, indexedFiles.length - 1)
								)}
								<div
									data-file-picker-root
									class="relative flex flex-wrap items-center justify-between gap-2 border-b border-zinc-800 bg-obsidian-surface/85 px-2.5 py-1.5"
								>
									<div class="flex min-w-0 flex-1 items-center gap-1.5">
										<span class="shrink-0 font-mono text-[11px] tabular-nums text-zinc-400">
											File {activeIdx + 1}/{files.length}
										</span>
										<button
											type="button"
											class="inline-flex min-w-0 max-w-full flex-1 cursor-pointer items-center justify-between gap-2 rounded-[5px] border border-zinc-700 bg-obsidian-elevated px-2.5 py-1 font-mono text-[11px] text-zinc-100 hover:border-teal-500/60"
											aria-haspopup="listbox"
											aria-expanded={pickerOpen}
											aria-label="Select file diff"
											onclick={() => toggleFilePicker(item.id, activeIdx)}
										>
											<span class="flex min-w-0 items-center gap-1.5">
												<span class={activeFile.op === 'DELETE' ? BADGE_ROSE_SOLID : BADGE_TEAL}>
													{activeFile.op || 'EDIT'}
												</span>
												<span class="truncate">{activeFile.path || '-'}</span>
											</span>
											<span class="shrink-0 text-zinc-400">{pickerOpen ? '\u25B4' : '\u25BE'}</span>
										</button>
									</div>
									<div class="flex shrink-0 items-center gap-1">
										<button
											type="button"
											class={BTN_XS}
											disabled={activeIdx <= 0}
											aria-label="Previous file"
											onclick={() => store.setActiveFileIndex(item.id, activeIdx - 1)}
										>
											Prev
										</button>
										<button
											type="button"
											class={BTN_XS}
											disabled={activeIdx >= files.length - 1}
											aria-label="Next file"
											onclick={() => store.setActiveFileIndex(item.id, activeIdx + 1)}
										>
											Next
										</button>
									</div>

									{#if pickerOpen}
										<div
											class="absolute top-full right-2.5 left-2.5 z-30 mt-1 overflow-hidden rounded-lg border border-zinc-700 bg-obsidian-surface shadow-xl"
											role="listbox"
											aria-label="Batch files"
										>
											<div class="border-b border-zinc-800 p-1.5">
												<input
													type="search"
													class="w-full rounded border border-zinc-700 bg-obsidian-canvas px-2 py-1 font-mono text-[11px] text-zinc-100 placeholder:text-zinc-500 focus:border-teal-500 focus:outline-none"
													placeholder="Filter files by path or op..."
													aria-label="Filter batch files"
													aria-activedescendant={indexedFiles.length > 0
														? `file-opt-${item.id}-${pickerHighlightIdx}`
														: undefined}
													bind:value={filePickerQuery}
													oninput={() => (rawFilePickerHighlightIdx = 0)}
													onkeydown={(e) =>
														handleFilePickerKeydown(e, item.id, indexedFiles, pickerHighlightIdx)}
													{@attach focusPickerInput}
												/>
											</div>
											<div class="max-h-56 overflow-y-auto p-1">
												{#if indexedFiles.length === 0}
													<div class="px-2 py-2.5 text-center text-[11px] text-zinc-500">
														No matching files.
													</div>
												{:else}
													{#each indexedFiles as entry, listIdx (entry.file.path + ':' + entry.idx)}
														<button
															id={`file-opt-${item.id}-${listIdx}`}
															type="button"
															role="option"
															aria-selected={entry.idx === activeIdx}
															class="flex w-full cursor-pointer items-center gap-2 rounded border px-2 py-1 text-left font-mono text-[11px] {listIdx ===
															pickerHighlightIdx
																? 'border-teal-500/45 bg-teal-500/18 text-teal-200'
																: entry.idx === activeIdx
																	? 'border-transparent bg-obsidian-elevated/80 text-teal-300'
																	: 'border-transparent text-zinc-300 hover:bg-obsidian-elevated'}"
															onmouseenter={() => (rawFilePickerHighlightIdx = listIdx)}
															onclick={() => selectPickerFile(item.id, entry.idx)}
														>
															<span class="w-5 shrink-0 text-right tabular-nums text-zinc-500">
																{entry.idx + 1}.
															</span>
															<span class={entry.file.op === 'DELETE' ? BADGE_ROSE_SOLID : BADGE_TEAL}>
																{entry.file.op || 'EDIT'}
															</span>
															<span class="min-w-0 flex-1 truncate">{entry.file.path || '-'}</span>
														</button>
													{/each}
												{/if}
											</div>
										</div>
									{/if}
								</div>
							{/if}

							<div
								class="flex flex-wrap items-center justify-between gap-2 border-b border-zinc-800 bg-obsidian-surface/65 px-3 py-1.5 font-mono text-[11px] text-zinc-400"
							>
								<span class="min-w-0 max-w-full flex-[1_1_160px] truncate" title={metaPathText}>
									{metaPathText}
								</span>
								<div class="flex min-w-0 max-w-full shrink-0 flex-wrap items-center gap-2">
									<span>
										{activeFile.baseFileHash || '-'} &middot; {activeFile.hunkCount ?? 0} hunk(s)
									</span>
									<button
										type="button"
										class={BTN_XS}
										onclick={() => copyActiveFileDiff(activeFile)}
									>
										Copy Diff
									</button>
								</div>
							</div>

							{#if activeFile.op === 'DELETE'}
								{const previewLines = $derived(activeFile.deletePreviewLines ?? [])}
								<div
									class="border-b border-rose-600/35 bg-rose-600/12 p-3 text-xs break-words [overflow-wrap:anywhere] text-rose-200"
								>
									<div class="mb-1 font-bold">DELETE WARNING &mdash; Permanent File Removal</div>
									<div class="font-mono">
										Path: {activeFile.path || '-'} &middot; Size: {activeFile.sizeBytes ?? 0} bytes
										&middot; {activeFile.baseFileHash || '-'}
									</div>
								</div>
								<div class="max-h-80 max-w-full overflow-auto font-mono text-xs leading-normal">
									<table class="w-full border-collapse">
										<tbody>
											{#if previewLines.length === 0}
												<tr class="text-zinc-400">
													<td class={DIFF_LN}></td>
													<td class={DIFF_CODE}>(Empty file)</td>
												</tr>
											{:else}
												{#each previewLines as line, lineIdx (lineIdx)}
													<tr class="border-l-[3px] border-l-rose-600 bg-rose-600/16 text-rose-300">
														<td class={DIFF_LN}>{lineIdx + 1}</td>
														<td class={DIFF_CODE}>{String(line)}</td>
													</tr>
												{/each}
											{/if}
										</tbody>
									</table>
								</div>
							{:else}
								<div class="max-h-80 max-w-full overflow-auto font-mono text-xs leading-normal">
									<table class="w-full border-collapse">
										<tbody>
											{#each activeFile.diffLines ?? [] as line, lineIdx (lineIdx)}
												<tr class={diffRowClass(line.type)}>
													<td class={DIFF_LN}>{line.oldNum != null ? String(line.oldNum) : ''}</td>
													<td class={DIFF_LN}>{line.newNum != null ? String(line.newNum) : ''}</td>
													<td class={DIFF_CODE}>{formatDiffLineText(line)}</td>
												</tr>
											{/each}
										</tbody>
									</table>
								</div>
							{/if}
						</div>
					{/if}
				{:else if item.tool === 'run_checks' && item.checkPayload}
					{const cp = $derived(item.checkPayload)}
					<div
						class="grid grid-cols-1 gap-0.5 border-y border-zinc-800 bg-obsidian-canvas px-3 py-2.5 text-xs text-zinc-200 sm:grid-cols-[125px_1fr] sm:gap-x-3 sm:gap-y-1.5 sm:px-3.5"
					>
						<div class={INSPECT_K}>Executable</div>
						<div class={INSPECT_V}>
							<span>{cp.executable || ''} </span>
							<span class={BADGE_TEAL}>Direct ArgumentList &middot; No Shell &middot; Scrubbed Env</span>
						</div>
						<div class={INSPECT_K}>Arguments</div>
						<div class={INSPECT_V}>{(cp.arguments ?? []).join(' ')}</div>
						<div class={INSPECT_K}>Working Dir</div>
						<div class={INSPECT_V}>{cp.workingDir || '-'}</div>
						<div class={INSPECT_K}>Process Guard</div>
						<div class={INSPECT_V}>{store.state?.host?.processGuardKind || '-'}</div>
					</div>
				{:else if item.tool === 'oauth_authorize' && oauthPayload}
					<div
						class="grid grid-cols-1 gap-0.5 border-y border-zinc-800 bg-obsidian-canvas px-3 py-2.5 text-xs text-zinc-200 sm:grid-cols-[125px_1fr] sm:gap-x-3 sm:gap-y-1.5 sm:px-3.5"
					>
						<div class={INSPECT_K}>Client</div>
						<div class={INSPECT_V}>{oauthPayload.clientName || '-'}</div>
						<div class={INSPECT_K}>Client ID</div>
						<div class={INSPECT_V}>{oauthPayload.clientId || '-'}</div>
						<div class={INSPECT_K}>Redirect Host</div>
						<div class={INSPECT_V}>{oauthPayload.redirectHost || '-'}</div>
						<div class={INSPECT_K}>Redirect URI</div>
						<div class={INSPECT_V}>{oauthPayload.redirectUri || '-'}</div>
						<div class={INSPECT_K}>PKCE &amp; Scope</div>
						<div class={INSPECT_V}>
							PKCE: {oauthPayload.pkceMethod || 'S256'} Verified &middot; Scope: {oauthPayload.scope ||
								'mcp:tools'}
						</div>
						<div class={INSPECT_K}>Source IP</div>
						<div class={INSPECT_V}>{oauthPayload.sourceIp || '-'}</div>
						<div class={INSPECT_K}>Token Policy</div>
						<div class={INSPECT_V}>
							Access {oauthPayload.accessTokenTtlHours ?? 24}h &middot; Refresh {oauthPayload.refreshTokenTtlDays ??
								30}d (Auto-Rotate)
						</div>
					</div>
				{/if}

				<div class="flex flex-col gap-2 px-3.5 py-2.5">
					<input
						type="text"
						class="{INPUT_BASE} w-full"
						placeholder={item.tool === 'oauth_authorize'
							? 'Optional rejection note...'
							: 'Rejection reason / correction guidance for MCP client (optional)...'}
						aria-label="Optional rejection reason"
						value={getReason(item)}
						oninput={(e) => store.setApprovalDraft(item.id, { reason: e.currentTarget.value })}
					/>

					<div class="flex flex-wrap items-center justify-between gap-2">
						<div
							class="flex flex-wrap items-center gap-1.5 [&>button]:max-[480px]:max-w-full [&>button]:max-[480px]:text-center [&>button]:max-[480px]:whitespace-normal"
						>
							<button
								type="button"
								class={BTN_EMERALD}
								disabled={resolving}
								onclick={() => store.resolveApproval(item.id, 'once', null, getReason(item))}
							>
								{item.tool === 'oauth_authorize' ? 'Approve Connection' : 'Approve Once'}
							</button>

							{#if canApproveForSession(item)}
								<button
									type="button"
									class={BTN_TEAL}
									disabled={resolving}
									onclick={() =>
										store.resolveApproval(
											item.id,
											'session',
											getSelectedScope(item),
											getReason(item)
										)}
								>
									Approve for Session
								</button>
								<select
									class="{SELECT_BASE} max-[480px]:w-full"
									aria-label="Session approval scope"
									value={getSelectedScope(item)}
									onchange={(e) => store.setApprovalDraft(item.id, { scope: e.currentTarget.value })}
								>
									{#each item.sessionScopeOptions as opt, idx (`${opt.scope}:${idx}`)}
										<option value={opt.scope}>{opt.label}</option>
									{/each}
								</select>
							{/if}
						</div>

						<button
							type="button"
							class={BTN_ROSE}
							disabled={resolving}
							onclick={() => store.resolveApproval(item.id, 'reject', null, getReason(item))}
						>
							Reject
						</button>
					</div>
				</div>
			</article>
		{/each}
	</div>
</div>
