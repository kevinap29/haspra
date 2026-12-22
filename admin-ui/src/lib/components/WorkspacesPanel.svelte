<script lang="ts">
	import type { AdminConsoleStore } from '../state/console.svelte';
	import type { AutoApproveOverride, WorkspacePolicy } from '../types/admin';
	import { dedupeStrings } from '../utils/format';

	let { store }: { store: AdminConsoleStore } = $props();

	let showSkeleton = $derived(!store.state || store.isBusy('sync-snapshot'));
	let workspaces = $derived(store.state?.workspaces ?? []);
	let hardGuardrails = $derived(dedupeStrings(store.state?.hardGuardrails));
	let allowedHosts = $derived(dedupeStrings(store.state?.host?.allowedHosts));

	let sdlcStatus = $derived(store.state?.host?.sdlcGuardrailStatus || 'Unknown');
	let sdlcPath = $derived(store.state?.host?.sdlcBundlePath || '');
	let sdlcText = $derived(
		!store.state
			? 'Loading...'
			: sdlcPath
				? `${sdlcStatus} \u00B7 ${sdlcPath}`
				: `${sdlcStatus} \u00B7 Not configured`
	);
	let sdlcTitle = $derived(
		sdlcPath
			? `${sdlcStatus} \u00B7 ${sdlcPath} (sdlc-guardrails.mjs Fail-Closed)`
			: `${sdlcStatus} \u00B7 No SDLC bundle configured`
	);
</script>

<div>
	<div class="section-hdr mb-2.5">
		<div>
			<h2 class="section-title">Workspace Allowlist</h2>
			<div class="hint-text">
				Only registered directories below can be accessed by connected MCP clients through logical
				aliases.
			</div>
		</div>
		<button
			id="btn-add-workspace"
			type="button"
			class="btn btn-teal"
			onclick={() => store.openWorkspaceModal(null)}
		>
			+ Add Workspace
		</button>
	</div>

	{#if showSkeleton}
		<div id="workspaces-skeleton" class="skeleton-box">
			<div class="skeleton-line" style="width:35%;"></div>
			<div class="skeleton-line" style="width:85%;"></div>
		</div>
	{:else}
		<div id="workspaces-grid" class="ws-grid">
			{#if workspaces.length === 0}
				<div class="empty-state" style="grid-column:1 / -1;">
					<div>
						No workspaces registered yet. Click &ldquo;+ Add Workspace&rdquo; to allowlist a local
						directory.
					</div>
				</div>
			{:else}
				{#each workspaces as ws (ws.alias)}
					{const branchText = $derived(
						ws.currentBranch
							? `branch: ${ws.currentBranch}${ws.isOnProtectedBranch ? ' (WRITE LOCKED)' : ''}`
							: 'not a git repository'
					)}
					{const branchBadgeClass = $derived(
						ws.isOnProtectedBranch
							? 'badge-rose'
							: ws.currentBranch
								? 'badge-teal'
								: 'badge-neutral'
					)}
					{const isBusy = $derived(store.isBusy(`ws:${ws.alias}`))}
					{const protectedBranches = $derived(dedupeStrings(ws.protectedBranches))}

					<article class="ws-card">
						<div class="ws-card-hdr">
							<div class="flex min-w-0 items-center gap-2">
								<strong class="mono truncate text-sm" title={ws.alias}>{ws.alias}</strong>
								<span class={`badge ${ws.enabled ? 'badge-emerald' : 'badge-neutral'}`}>
									{ws.enabled ? 'Enabled' : 'Disabled'}
								</span>
							</div>
							<button
								type="button"
								class="switch-btn"
								role="switch"
								aria-checked={ws.enabled ? 'true' : 'false'}
								aria-label={`Toggle workspace ${ws.alias}`}
								disabled={isBusy}
								onclick={() => store.updateWorkspacePatch(ws.alias, { enabled: !ws.enabled })}
							>
								<span class="switch-knob"></span>
							</button>
						</div>

						<div class="mono break-all hint-text">{ws.rootPath}</div>

						<div class="chips-wrap">
							<span class={`badge ${branchBadgeClass}`}>{branchText}</span>
							<span class="badge badge-neutral">
								Nested .gitignore: {ws.gitignoreFileCount || 0} files &middot; {ws.gitignoreRuleCount ||
									0} rules
							</span>
						</div>

						<div class="ws-controls-grid">
							<div>
								<span class="field-label">Policy</span>
								<select
									class="select w-full"
									aria-label={`Policy for ${ws.alias}`}
									value={ws.policy}
									disabled={isBusy}
									onchange={async (e) => {
										const sel = e.currentTarget;
										const prev = ws.policy;
										const ok = await store.updateWorkspacePatch(ws.alias, {
											policy: sel.value as WorkspacePolicy
										});
										if (!ok) {
											sel.value = prev;
										}
									}}
								>
									<option value="AskApprove">AskApprove</option>
									<option value="ReadOnly">ReadOnly</option>
								</select>
							</div>
							<div>
								<span class="field-label">Auto-Approve Override</span>
								<select
									class="select w-full"
									title="Gate 3 precedence: AlwaysAsk overrides Global Safe/Full; Safe caps Global Full at Safe"
									aria-label={`Auto-Approve override for ${ws.alias}`}
									value={ws.autoApproveOverride}
									disabled={isBusy}
									onchange={async (e) => {
										const sel = e.currentTarget;
										const prev = ws.autoApproveOverride;
										const ok = await store.updateWorkspacePatch(ws.alias, {
											autoApproveOverride: sel.value as AutoApproveOverride
										});
										if (!ok) {
											sel.value = prev;
										}
									}}
								>
									<option value="FollowGlobal">FollowGlobal</option>
									<option value="AlwaysAsk">AlwaysAsk</option>
									<option value="Safe">Safe (Cap)</option>
								</select>
							</div>
						</div>

						<div>
							<span class="field-label">Protected Branches</span>
							<div class="chips-wrap">
								{#each protectedBranches as branch, idx (`${branch}:${idx}`)}
									<span class="badge badge-neutral mono">{branch}</span>
								{/each}
							</div>
						</div>

						<div
							class="flex items-center justify-between pt-1.5"
							style="border-top:1px solid var(--border);"
						>
							<button
								type="button"
								class="btn btn-xs"
								onclick={() => store.openWorkspaceModal(ws)}
							>
								Edit
							</button>

							{#if store.confirmRemoveAlias === ws.alias}
								<div class="flex items-center gap-1.5">
									<span class="hint-text">Confirm?</span>
									<button
										type="button"
										class="btn btn-xs btn-rose"
										disabled={isBusy}
										onclick={() => store.deleteWorkspace(ws.alias)}
									>
										Remove
									</button>
									<button
										type="button"
										class="btn btn-xs"
										onclick={() => {
											store.confirmRemoveAlias = null;
										}}
									>
										Cancel
									</button>
								</div>
							{:else}
								<button
									type="button"
									class="btn btn-xs btn-rose-outline"
									onclick={() => {
										store.confirmRemoveAlias = ws.alias;
									}}
								>
									Remove
								</button>
							{/if}
						</div>
					</article>
				{/each}
			{/if}
		</div>
	{/if}
</div>

<!-- Gate 2 Hard Security Boundaries -->
<div class="card" style="padding:14px;">
	<div class="section-hdr mb-2.5">
		<h3 class="section-title">Gate 2 Hard Security Boundaries</h3>
		<span class="badge badge-emerald">Non-Overridable</span>
	</div>
	<div class="flex flex-col gap-2.5 text-xs">
		<div>
			<div class="field-label">Hard Secret Denylist (Case-Insensitive Read/Write Lock)</div>
			<div id="guardrail-denylist-chips" class="chips-wrap">
				{#each hardGuardrails as pat, idx (`${pat}:${idx}`)}
					<span class="badge badge-rose mono">{pat}</span>
				{/each}
			</div>
		</div>
		<div class="guardrail-grid">
			<div class="kv-row">
				<span style="color:var(--text-secondary);">SDLC Guardrail Bundle</span>
				<div class="flex min-w-0 items-center gap-2">
					<span id="guardrail-sdlc-status" class="mono truncate" title={sdlcTitle}>
						{sdlcText}
					</span>
					<button
						id="btn-configure-sdlc"
						type="button"
						class="btn btn-xs"
						onclick={() => store.openSdlcModal()}
					>
						Configure
					</button>
				</div>
			</div>
			<div class="kv-row">
				<span style="color:var(--text-secondary);">Admin Port (:5101)</span>
				<span class="mono">Localhost-Only &middot; Host Guard &middot; Anti-CSRF &middot; Strict CSP</span>
			</div>
		</div>
		<div>
			<div class="field-label">AllowedHosts (:5100 Public MCP Endpoint)</div>
			<div id="guardrail-allowed-hosts" class="chips-wrap">
				{#each allowedHosts as hostItem, idx (`${hostItem}:${idx}`)}
					<span class="badge badge-neutral mono">{hostItem}</span>
				{/each}
			</div>
		</div>
	</div>
</div>
