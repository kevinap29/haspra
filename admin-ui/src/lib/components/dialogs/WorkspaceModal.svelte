<script lang="ts">
	import { untrack } from 'svelte';
	import type { Attachment } from 'svelte/attachments';
	import type { AdminConsoleStore } from '../../state/console.svelte';
	import type { AutoApproveOverride, WorkspacePolicy } from '../../types/admin';
	import { dedupeStrings, isValidAlias, validateRootPath } from '../../utils/format';

	let { store }: { store: AdminConsoleStore } = $props();

	let alias = $state('');
	let rootPath = $state('');
	let policy = $state<WorkspacePolicy>('AskApprove');
	let autoApproveOverride = $state<AutoApproveOverride>('FollowGlobal');
	let branchesText = $state('main, master, production');
	let enabled = $state(true);
	let formError = $state<string | null>(null);
	let saving = $state(false);

	let editing = $derived(store.editingWorkspace);
	let isEditMode = $derived(Boolean(editing));

	let dialogEl: HTMLDialogElement | null = null;

	const mountDialog: Attachment<HTMLDialogElement> = (dialog) => {
		dialogEl = dialog;
		const isEdit = untrack(() => {
			const ws = store.editingWorkspace;
			alias = ws ? ws.alias : '';
			rootPath = ws ? ws.rootPath : '';
			policy = ws ? ws.policy : 'AskApprove';
			autoApproveOverride = ws ? ws.autoApproveOverride : 'FollowGlobal';
			branchesText = ws
				? dedupeStrings(ws.protectedBranches).join(', ')
				: 'main, master, production';
			enabled = ws ? Boolean(ws.enabled) : true;
			formError = null;
			saving = false;
			return Boolean(ws);
		});

		if (!dialog.open) {
			dialog.showModal();
		}
		const focusTarget = dialog.querySelector<HTMLInputElement>(
			isEdit ? '#ws-root-path' : '#ws-alias'
		);
		focusTarget?.focus();

		return () => {
			if (dialog.open) {
				dialog.close();
			}
			if (dialogEl === dialog) {
				dialogEl = null;
			}
		};
	};

	function closeDialog(): void {
		if (dialogEl?.open) {
			dialogEl.close();
		}
		store.closeWorkspaceModal();
	}

	async function handleSubmit(e: SubmitEvent): Promise<void> {
		e.preventDefault();
		if (saving) return;

		const trimmedAlias = alias.trim();
		const trimmedPath = rootPath.trim();
		const branches = dedupeStrings(branchesText.split(','));

		if (!isEditMode && !isValidAlias(trimmedAlias)) {
			formError = 'Alias must match ^[a-z0-9][a-z0-9-]{1,31}$';
			return;
		}
		const pathErr = validateRootPath(trimmedPath);
		if (pathErr) {
			formError = pathErr;
			return;
		}

		formError = null;
		saving = true;
		try {
			const err = await store.saveWorkspace({
				alias: trimmedAlias,
				rootPath: trimmedPath,
				policy,
				autoApproveOverride,
				protectedBranches: branches.length ? branches : ['main', 'master', 'production'],
				enabled
			});
			if (err) {
				formError = err;
			} else if (dialogEl?.open) {
				dialogEl.close();
			}
		} finally {
			saving = false;
		}
	}
</script>

{#if store.workspaceModalOpen}
	<dialog
		id="dlg-workspace"
		aria-labelledby="ws-dlg-title"
		{@attach mountDialog}
		onclose={() => store.closeWorkspaceModal()}
	>
		<form id="ws-form" method="dialog" novalidate onsubmit={handleSubmit}>
			<div class="dlg-hdr">
				<span id="ws-dlg-title">
					{editing ? `Edit Workspace: ${editing.alias}` : 'Add Workspace'}
				</span>
				<button
					id="btn-ws-close-x"
					type="button"
					class="btn btn-xs btn-icon"
					aria-label="Close workspace modal"
					onclick={closeDialog}
				>
					&times;
				</button>
			</div>

			<div class="dlg-body">
				{#if formError}
					<div id="ws-form-error" class="form-error">{formError}</div>
				{/if}

				<div>
					<label class="field-label" for="ws-alias">Logical Alias (^[a-z0-9][a-z0-9-]&#123;1,31&#125;$)</label>
					<input
						id="ws-alias"
						type="text"
						class="input mono w-full"
						placeholder="e.g. my-app"
						required
						disabled={isEditMode}
						bind:value={alias}
					/>
				</div>

				<div>
					<label class="field-label" for="ws-root-path">Local Root Path</label>
					<input
						id="ws-root-path"
						type="text"
						class="input mono w-full"
						placeholder="e.g. C:\Projects\my-app"
						required
						bind:value={rootPath}
					/>
				</div>

				<div class="dlg-grid-2">
					<div>
						<label class="field-label" for="ws-policy">Policy</label>
						<select id="ws-policy" class="select w-full" bind:value={policy}>
							<option value="AskApprove">AskApprove</option>
							<option value="ReadOnly">ReadOnly</option>
						</select>
					</div>
					<div>
						<label class="field-label" for="ws-auto-override">Auto-Approve Override</label>
						<select id="ws-auto-override" class="select w-full" bind:value={autoApproveOverride}>
							<option value="FollowGlobal">FollowGlobal</option>
							<option value="AlwaysAsk">AlwaysAsk</option>
							<option value="Safe">Safe</option>
						</select>
					</div>
				</div>

				<div>
					<label class="field-label" for="ws-branches">Protected Branches (comma-separated)</label>
					<input id="ws-branches" type="text" class="input mono w-full" bind:value={branchesText} />
				</div>

				<label class="flex cursor-pointer items-center gap-2 text-xs">
					<input id="ws-enabled" type="checkbox" bind:checked={enabled} />
					<span>Workspace Enabled</span>
				</label>
			</div>

			<div class="dlg-ftr">
				<button
					id="btn-ws-cancel"
					type="button"
					class="btn"
					onclick={closeDialog}
				>
					Cancel
				</button>
				<button id="btn-ws-save" type="submit" class="btn btn-teal" disabled={saving}>
					Save Workspace
				</button>
			</div>
		</form>
	</dialog>
{/if}
