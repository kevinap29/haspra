<script lang="ts">
	import type { AdminConsoleStore } from '../state/console.svelte';
	import type { AutoApproveOverride, WorkspacePolicy } from '../types/admin';
	import {
		BADGE_EMERALD,
		BADGE_NEUTRAL,
		BADGE_ROSE,
		BADGE_TEAL,
		BTN_TEAL,
		BTN_XS,
		BTN_XS_ROSE,
		BTN_XS_ROSE_OUTLINE,
		CARD_SURFACE,
		EMPTY_STATE,
		FIELD_LABEL,
		HINT_TEXT,
		KV_ROW,
		SECTION_HDR,
		SECTION_TITLE,
		SELECT_BASE,
		SKELETON_BOX,
		SKELETON_LINE
	} from '../ui/styles';
	import { dedupeStrings } from '../utils/format';

	const CHIP_LIMIT = 8;

	let { store }: { store: AdminConsoleStore } = $props();

	let showAllDenylist = $state(false);
	let showAllHosts = $state(false);
	let expandedBranchesByAlias = $state<Record<string, boolean>>({});

	let showSkeleton = $derived(!store.state || store.isBusy('sync-snapshot'));
	let workspaces = $derived(store.state?.workspaces ?? []);
	let hardGuardrails = $derived(dedupeStrings(store.state?.hardGuardrails));
	let visibleHardGuardrails = $derived(
		showAllDenylist ? hardGuardrails : hardGuardrails.slice(0, CHIP_LIMIT)
	);
	let allowedHosts = $derived(dedupeStrings(store.state?.host?.allowedHosts));
	let visibleAllowedHosts = $derived(
		showAllHosts ? allowedHosts : allowedHosts.slice(0, CHIP_LIMIT)
	);

	let sdlcStatus = $derived(store.state?.host?.sdlcGuardrailStatus || 'Unknown');
	let sdlcPath = $derived(store.state?.host?.sdlcBundlePath || '');
	let sdlcText = $derived(
		!store.state
			? 'Loading...'
			: sdlcPath
				? `${sdlcStatus} \u00B7 ${sdlcPath}`
				: sdlcStatus === 'BuiltIn'
					? 'BuiltIn \u00B7 Embedded Pack (Zero Node.js)'
					: `${sdlcStatus} \u00B7 Not configured`
	);
	let sdlcTitle = $derived(
		sdlcPath
			? `${sdlcStatus} \u00B7 ${sdlcPath} (sdlc-guardrails.mjs Fail-Closed)`
			: sdlcStatus === 'BuiltIn'
				? 'BuiltIn \u00B7 Embedded SDLC Pack (Native C# Guardrails & Verify Gate)'
				: `${sdlcStatus} \u00B7 No SDLC bundle configured`
	);

	function toggleBranchesExpanded(alias: string): void {
		expandedBranchesByAlias = {
			...expandedBranchesByAlias,
			[alias]: !expandedBranchesByAlias[alias]
		};
	}

	const CHIP_TOGGLE_BTN =
		'inline-flex cursor-pointer items-center rounded border border-slate-300 bg-slate-50 px-1.5 py-px text-[10px] font-semibold text-teal-700 transition-colors hover:border-teal-500 dark:border-zinc-700 dark:bg-obsidian-canvas dark:text-teal-400';
</script>

<div>
	<div class="{SECTION_HDR} mb-2.5">
		<div>
			<h2 class={SECTION_TITLE}>Workspace Allowlist</h2>
			<div class={HINT_TEXT}>
				Only registered directories below can be accessed by connected MCP clients through logical
				aliases.
			</div>
		</div>
		<button
			id="btn-add-workspace"
			type="button"
			class={BTN_TEAL}
			onclick={() => store.openWorkspaceModal(null)}
		>
			+ Add Workspace
		</button>
	</div>

	{#if showSkeleton}
		<div id="workspaces-skeleton" class={SKELETON_BOX}>
			<div class="{SKELETON_LINE} w-[35%]"></div>
			<div class="{SKELETON_LINE} w-[85%]"></div>
		</div>
	{:else}
		<div id="workspaces-grid" class="grid grid-cols-1 gap-3 xl:grid-cols-2 [&>*]:min-w-0">
			{#if workspaces.length === 0}
				<div class="{EMPTY_STATE} col-span-full">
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
							? BADGE_ROSE
							: ws.currentBranch
								? BADGE_TEAL
								: BADGE_NEUTRAL
					)}
					{const isBusy = $derived(store.isBusy(`ws:${ws.alias}`))}
					{const protectedBranches = $derived(dedupeStrings(ws.protectedBranches))}
					{const showAllWsBranches = $derived(Boolean(expandedBranchesByAlias[ws.alias]))}
					{const visibleBranches = $derived(
						showAllWsBranches ? protectedBranches : protectedBranches.slice(0, CHIP_LIMIT)
					)}

					<article
						class="flex max-w-full min-w-0 flex-col gap-2.5 rounded-[10px] border border-slate-200 bg-white p-3.5 dark:border-zinc-800 dark:bg-obsidian-surface"
					>
						<div class="flex flex-wrap items-center justify-between gap-x-2 gap-y-1.5">
							<div class="flex min-w-0 items-center gap-2">
								<strong class="truncate font-mono text-sm" title={ws.alias}>{ws.alias}</strong>
								<span class={ws.enabled ? BADGE_EMERALD : BADGE_NEUTRAL}>
									{ws.enabled ? 'Enabled' : 'Disabled'}
								</span>
							</div>
							<button
								type="button"
								class="relative inline-flex h-5 w-[38px] shrink-0 cursor-pointer items-center rounded-full border p-0.5 transition-colors disabled:cursor-not-allowed disabled:opacity-45 {ws.enabled
									? 'border-teal-500 bg-teal-600'
									: 'border-slate-300 bg-slate-100 dark:border-zinc-700 dark:bg-obsidian-elevated'}"
								role="switch"
								aria-checked={ws.enabled ? 'true' : 'false'}
								aria-label={`Toggle workspace ${ws.alias}`}
								disabled={isBusy}
								onclick={() => store.updateWorkspacePatch(ws.alias, { enabled: !ws.enabled })}
							>
								<span
									class="h-3.5 w-3.5 rounded-full bg-white transition-transform {ws.enabled
										? 'translate-x-[18px]'
										: 'translate-x-0'}"
								></span>
							</button>
						</div>

						<div class="{HINT_TEXT} break-all font-mono">{ws.rootPath}</div>

						<div class="flex flex-wrap gap-[5px]">
							<span class={branchBadgeClass}>{branchText}</span>
							<span class={BADGE_NEUTRAL}>
								Nested .gitignore: {ws.gitignoreFileCount || 0} files &middot; {ws.gitignoreRuleCount ||
									0} rules
							</span>
						</div>

						<div class="grid grid-cols-1 gap-2 min-[521px]:grid-cols-2">
							<div>
								<span class={FIELD_LABEL}>Policy</span>
								<select
									class="{SELECT_BASE} w-full"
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
								<span class={FIELD_LABEL}>Auto-Approve Override</span>
								<select
									class="{SELECT_BASE} w-full"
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
							<span class={FIELD_LABEL}>Protected Branches</span>
							<div class="flex flex-wrap gap-[5px]">
								{#each visibleBranches as branch, idx (`${branch}:${idx}`)}
									<span class="{BADGE_NEUTRAL} font-mono">{branch}</span>
								{/each}
								{#if protectedBranches.length > CHIP_LIMIT}
									<button
										type="button"
										class={CHIP_TOGGLE_BTN}
										onclick={() => toggleBranchesExpanded(ws.alias)}
									>
										{showAllWsBranches
											? 'Show less'
											: `+${protectedBranches.length - CHIP_LIMIT} more`}
									</button>
								{/if}
							</div>
						</div>

						<div
							class="flex items-center justify-between border-t border-slate-200 pt-1.5 dark:border-zinc-800"
						>
							<button
								type="button"
								class={BTN_XS}
								onclick={() => store.openWorkspaceModal(ws)}
							>
								Edit
							</button>

							{#if store.confirmRemoveAlias === ws.alias}
								<div class="flex items-center gap-1.5">
									<span class={HINT_TEXT}>Confirm?</span>
									<button
										type="button"
										class={BTN_XS_ROSE}
										disabled={isBusy}
										onclick={() => store.deleteWorkspace(ws.alias)}
									>
										Remove
									</button>
									<button
										type="button"
										class={BTN_XS}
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
									class={BTN_XS_ROSE_OUTLINE}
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
<div class="{CARD_SURFACE} p-3.5">
	<div class="{SECTION_HDR} mb-2.5">
		<h3 class={SECTION_TITLE}>Gate 2 Hard Security Boundaries</h3>
		<span class={BADGE_EMERALD}>Non-Overridable</span>
	</div>
	<div class="flex flex-col gap-2.5 text-xs">
		<div>
			<div class={FIELD_LABEL}>Hard Secret Denylist (Case-Insensitive Read/Write Lock)</div>
			<div id="guardrail-denylist-chips" class="flex flex-wrap gap-[5px]">
				{#each visibleHardGuardrails as pat, idx (`${pat}:${idx}`)}
					<span class="{BADGE_ROSE} font-mono">{pat}</span>
				{/each}
				{#if hardGuardrails.length > CHIP_LIMIT}
					<button
						type="button"
						class={CHIP_TOGGLE_BTN}
						onclick={() => (showAllDenylist = !showAllDenylist)}
					>
						{showAllDenylist ? 'Show less' : `+${hardGuardrails.length - CHIP_LIMIT} more`}
					</button>
				{/if}
			</div>
		</div>
		<div class="grid grid-cols-[repeat(auto-fit,minmax(min(240px,100%),1fr))] gap-2.5 [&>*]:min-w-0">
			<div class={KV_ROW}>
				<span class="shrink-0 text-slate-600 dark:text-zinc-400">SDLC Guardrail Bundle</span>
				<div class="flex min-w-0 max-w-full items-center gap-2 max-[520px]:w-full max-[520px]:justify-between">
					<span id="guardrail-sdlc-status" class="min-w-0 flex-1 truncate font-mono" title={sdlcTitle}>
						{sdlcText}
					</span>
					<button
						id="btn-configure-sdlc"
						type="button"
						class={BTN_XS}
						onclick={() => store.openSdlcModal()}
					>
						Configure
					</button>
				</div>
			</div>
			<div class={KV_ROW}>
				<span class="shrink-0 text-slate-600 dark:text-zinc-400">Admin Port (:5101)</span>
				<span class="font-mono max-[520px]:[overflow-wrap:anywhere]">
					Localhost-Only &middot; Host Guard &middot; Anti-CSRF &middot; Strict CSP
				</span>
			</div>
		</div>
		<div>
			<div class={FIELD_LABEL}>AllowedHosts (:5100 Public MCP Endpoint)</div>
			<div id="guardrail-allowed-hosts" class="flex flex-wrap gap-[5px]">
				{#each visibleAllowedHosts as hostItem, idx (`${hostItem}:${idx}`)}
					<span class="{BADGE_NEUTRAL} font-mono">{hostItem}</span>
				{/each}
				{#if allowedHosts.length > CHIP_LIMIT}
					<button
						type="button"
						class={CHIP_TOGGLE_BTN}
						onclick={() => (showAllHosts = !showAllHosts)}
					>
						{showAllHosts ? 'Show less' : `+${allowedHosts.length - CHIP_LIMIT} more`}
					</button>
				{/if}
			</div>
		</div>
	</div>
</div>
