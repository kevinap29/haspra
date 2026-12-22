<script lang="ts">
	import type { AdminConsoleStore } from '../state/console.svelte';
	import type { PendingApprovalDto, PreparedEditFileDto } from '../types/admin';
	import {
		canApproveForSession,
		formatCountdown,
		formatDiffLineText,
		formatHeartbeatText,
		getOAuthPayload
	} from '../utils/format';

	let { store }: { store: AdminConsoleStore } = $props();

	let showSkeleton = $derived(!store.state || store.isBusy('sync-snapshot'));
	let approvals = $derived(store.state?.pendingApprovals ?? []);

	function opBadgeClass(op: string): string {
		if (op === 'DELETE') return 'badge-rose-solid';
		if (op === 'CREATE') return 'badge-emerald';
		if (op === 'OVERWRITE') return 'badge-amber';
		return 'badge-teal';
	}

	function diffRowClass(type: string): string {
		if (type === 'hunk') return 'diff-hunk';
		if (type === 'add') return 'diff-add';
		if (type === 'del') return 'diff-del';
		return 'diff-ctx';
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
</script>

<div class="col-scroll">
	<div class="section-hdr">
		<h2 class="section-title">
			<span>Pending Approvals</span>
			<span id="queue-count-badge" class="badge badge-amber tabular">{store.state ? approvals.length : '...'}</span>
		</h2>
		<span class="hint-text shortcuts-hint">
			Shortcuts: <kbd>A</kbd> Once &middot; <kbd>S</kbd> Session &middot; <kbd>R</kbd> Reject (top card)
		</span>
	</div>

	{#if showSkeleton}
		<div id="approvals-skeleton" class="skeleton-box">
			<div class="skeleton-line" style="width:42%;"></div>
			<div class="skeleton-line" style="width:92%;height:48px;"></div>
			<div class="skeleton-line" style="width:60%;"></div>
		</div>
	{:else if approvals.length === 0}
		<div id="approvals-empty" class="empty-state">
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
				Queue is empty. Read-only tools run automatically; <code>apply_edits</code>,
				<code>run_checks</code>, and OAuth connection requests pause here for approval.
			</div>
		</div>
	{/if}

	<div id="approvals-list" class="flex flex-col gap-3">
		{#each approvals as item (item.id)}
			{const remainingMs = $derived(Math.max(0, new Date(item.expiresUtc).getTime() - store.nowMs))}
			{const totalMs = $derived((item.timeoutSeconds || 75) * 1000)}
			{const pct = $derived(Math.max(0, Math.min(100, (remainingMs / totalMs) * 100)))}
			{const secLeft = $derived(remainingMs / 1000)}
			{const barColor = $derived(
				secLeft < 10 ? 'var(--rose-600)' : secLeft < 20 ? 'var(--amber-500)' : 'var(--teal-500)'
			)}
			{const oauthPayload = $derived(getOAuthPayload(item))}
			{const resolving = $derived(store.isBusy(`resolve:${item.id}`))}

			<article class="approval-card" data-approval-id={item.id}>
				<div class="countdown-strip-track">
					<div
						class="countdown-strip-fill"
						data-countdown-bar={item.id}
						style={`width:${pct.toFixed(1)}%;background:${barColor};`}
					></div>
				</div>

				<div class="approval-hdr">
					<div class="approval-meta">
						<span class="badge badge-neutral mono">{item.tool}</span>

						{#if item.tool === 'apply_edits' && item.editPayload}
							{const editFiles = $derived(item.editPayload.files ?? [])}
							{const domOp = $derived(item.editPayload.dominantOp || 'EDIT')}
							<span class={`badge ${opBadgeClass(domOp)}`}>{domOp}</span>
							<span class="pill mono">{item.workspace}</span>
							{#if item.branch}
								<span class="pill mono">{item.branch}</span>
							{/if}
							<span class="hint-text mono">
								{editFiles.length} file(s) &middot; +{item.editPayload.totalAdditions || 0} / -{item
									.editPayload.totalDeletions || 0} lines
							</span>
							{#if item.editPayload.atomicPreCheckOk}
								<span class="badge badge-emerald">Atomic Pre-Check OK (SHA-256)</span>
							{/if}
						{:else if item.tool === 'run_checks' && item.checkPayload}
							<span class="pill mono">{item.workspace}</span>
							{#if item.branch}
								<span class="pill mono">{item.branch}</span>
							{/if}
							<span
								class="badge badge-emerald"
								title={(item.checkPayload.guardrailRulesChecked ?? []).join('\n')}
							>
								sdlc-guardrails.mjs: {item.checkPayload.guardrailStatus || 'PASS'}
							</span>
						{:else if item.tool === 'oauth_authorize'}
							<span class="badge badge-rose">Manual Approval Required &mdash; Never Auto-Approved</span>
						{/if}

						{#if item.highRisk && item.tool !== 'oauth_authorize'}
							<span class="badge badge-rose">{item.highRiskReason || 'High Risk'}</span>
						{/if}
					</div>

					<div class="timer-box">
						<div
							class={secLeft < 10
								? 'timer-value mono tabular timer-critical'
								: 'timer-value mono tabular'}
							data-countdown-text={item.id}
						>
							{secLeft < 10
								? `${formatCountdown(remainingMs)} Auto-Rejecting...`
								: formatCountdown(remainingMs)}
						</div>
						<div class="timer-hb mono" data-heartbeat-text={item.id}>
							{formatHeartbeatText(item.lastHeartbeatUtc)}
						</div>
					</div>
				</div>

				{#if item.tool === 'apply_edits' && item.editPayload}
					{const files = $derived(item.editPayload.files ?? [])}
					{#if files.length === 0}
						<div class="tech-dark px-3.5 py-3 text-xs text-zinc-400">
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

						<div class="tech-dark">
							<div class="diff-file-tabs">
								{#each files as f, idx (f.path + ':' + idx)}
									<button
										type="button"
										class={idx === activeIdx ? 'diff-file-tab mono active' : 'diff-file-tab mono'}
										onclick={() => store.setActiveFileIndex(item.id, idx)}
									>
										<span class={`badge ${f.op === 'DELETE' ? 'badge-rose-solid' : 'badge-teal'}`}>
											{f.op || 'EDIT'}
										</span>
										<span>{f.path || '-'}</span>
									</button>
								{/each}
							</div>

							<div class="diff-file-meta mono">
								<span class="truncate" style="min-width:0;flex:1 1 160px;" title={metaPathText}>
									{metaPathText}
								</span>
								<div class="flex shrink-0 items-center gap-2">
									<span>
										{activeFile.baseFileHash || '-'} &middot; {activeFile.hunkCount ?? 0} hunk(s)
									</span>
									<button
										type="button"
										class="btn btn-xs"
										onclick={() => copyActiveFileDiff(activeFile)}
									>
										Copy Diff
									</button>
								</div>
							</div>

							{#if activeFile.op === 'DELETE'}
								{const previewLines = $derived(activeFile.deletePreviewLines ?? [])}
								<div class="delete-warning-box">
									<div class="mb-1 font-bold">DELETE WARNING &mdash; Permanent File Removal</div>
									<div class="mono">
										Path: {activeFile.path || '-'} &middot; Size: {activeFile.sizeBytes ?? 0} bytes
										&middot; {activeFile.baseFileHash || '-'}
									</div>
								</div>
								<div class="diff-scroll">
									<table class="diff-table">
										<tbody>
											{#if previewLines.length === 0}
												<tr class="diff-row diff-ctx">
													<td class="diff-ln"></td>
													<td>(Empty file)</td>
												</tr>
											{:else}
												{#each previewLines as line, lineIdx (lineIdx)}
													<tr class="diff-row diff-del">
														<td class="diff-ln">{lineIdx + 1}</td>
														<td>{String(line)}</td>
													</tr>
												{/each}
											{/if}
										</tbody>
									</table>
								</div>
							{:else}
								<div class="diff-scroll">
									<table class="diff-table">
										<tbody>
											{#each activeFile.diffLines ?? [] as line, lineIdx (lineIdx)}
												<tr class={`diff-row ${diffRowClass(line.type)}`}>
													<td class="diff-ln">{line.oldNum != null ? String(line.oldNum) : ''}</td>
													<td class="diff-ln">{line.newNum != null ? String(line.newNum) : ''}</td>
													<td>{formatDiffLineText(line)}</td>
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
					<div class="tech-dark inspect-kv">
						<div class="inspect-k">Executable</div>
						<div class="inspect-v mono">
							<span>{cp.executable || ''} </span>
							<span class="badge badge-teal">Direct ArgumentList &middot; No Shell &middot; Scrubbed Env</span>
						</div>
						<div class="inspect-k">Arguments</div>
						<div class="inspect-v mono">{(cp.arguments ?? []).join(' ')}</div>
						<div class="inspect-k">Working Dir</div>
						<div class="inspect-v mono">{cp.workingDir || '-'}</div>
						<div class="inspect-k">Process Guard</div>
						<div class="inspect-v mono">{store.state?.host?.processGuardKind || '-'}</div>
					</div>
				{:else if item.tool === 'oauth_authorize' && oauthPayload}
					<div class="tech-dark inspect-kv">
						<div class="inspect-k">Client</div>
						<div class="inspect-v mono">{oauthPayload.clientName || '-'}</div>
						<div class="inspect-k">Client ID</div>
						<div class="inspect-v mono">{oauthPayload.clientId || '-'}</div>
						<div class="inspect-k">Redirect Host</div>
						<div class="inspect-v mono">{oauthPayload.redirectHost || '-'}</div>
						<div class="inspect-k">Redirect URI</div>
						<div class="inspect-v mono">{oauthPayload.redirectUri || '-'}</div>
						<div class="inspect-k">PKCE &amp; Scope</div>
						<div class="inspect-v mono">
							PKCE: {oauthPayload.pkceMethod || 'S256'} Verified &middot; Scope: {oauthPayload.scope ||
								'mcp:tools'}
						</div>
						<div class="inspect-k">Source IP</div>
						<div class="inspect-v mono">{oauthPayload.sourceIp || '-'}</div>
						<div class="inspect-k">Token Policy</div>
						<div class="inspect-v mono">
							Access {oauthPayload.accessTokenTtlHours ?? 24}h &middot; Refresh {oauthPayload.refreshTokenTtlDays ??
								30}d (Auto-Rotate)
						</div>
					</div>
				{/if}

				<div class="approval-footer">
					<input
						type="text"
						class="input w-full"
						placeholder={item.tool === 'oauth_authorize'
							? 'Optional rejection note...'
							: 'Rejection reason / correction guidance for MCP client (optional)...'}
						aria-label="Optional rejection reason"
						value={getReason(item)}
						oninput={(e) => store.setApprovalDraft(item.id, { reason: e.currentTarget.value })}
					/>

					<div class="approval-actions">
						<div class="approval-btn-group">
							<button
								type="button"
								class="btn btn-emerald"
								disabled={resolving}
								onclick={() => store.resolveApproval(item.id, 'once', null, getReason(item))}
							>
								{item.tool === 'oauth_authorize' ? 'Approve Connection' : 'Approve Once'}
							</button>

							{#if canApproveForSession(item)}
								<button
									type="button"
									class="btn btn-teal"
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
									class="select"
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
							class="btn btn-rose"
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
