<script lang="ts">
	import type { Attachment } from 'svelte/attachments';
	import type { AdminConsoleStore } from '../../state/console.svelte';

	let { store }: { store: AdminConsoleStore } = $props();

	let req = $derived(store.revokeModal);

	const mountDialog: Attachment<HTMLDialogElement> = (dialog) => {
		if (!dialog.open) {
			dialog.showModal();
		}
		return () => {
			if (dialog.open) {
				dialog.close();
			}
		};
	};
</script>

{#if req}
	<dialog
		id="dlg-revoke-confirm"
		aria-labelledby="revoke-dlg-title"
		{@attach mountDialog}
		onclose={() => store.closeRevokeConfirm()}
	>
		<div class="dlg-hdr">
			<span id="revoke-dlg-title">{req.title}</span>
		</div>
		<div class="dlg-body">
			<p id="revoke-dlg-desc" class="m-0" style="color:var(--text-secondary);">
				{req.description}
			</p>
		</div>
		<div class="dlg-ftr">
			<button
				id="btn-revoke-cancel"
				type="button"
				class="btn"
				onclick={() => store.closeRevokeConfirm()}
			>
				Cancel
			</button>
			<button
				id="btn-revoke-confirm"
				type="button"
				class="btn btn-rose"
				disabled={store.isBusy('revoke-confirm')}
				onclick={() => store.confirmRevoke()}
			>
				Confirm Revoke
			</button>
		</div>
	</dialog>
{/if}
