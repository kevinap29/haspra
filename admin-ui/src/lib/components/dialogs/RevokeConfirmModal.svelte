<script lang="ts">
	import type { Attachment } from 'svelte/attachments';
	import type { AdminConsoleStore } from '../../state/console.svelte';
	import {
		BTN_DEFAULT,
		BTN_ROSE,
		DIALOG_BASE,
		DLG_BODY,
		DLG_FTR,
		DLG_HDR
	} from '../../ui/styles';

	let { store }: { store: AdminConsoleStore } = $props();

	let req = $derived(store.revokeModal);

	let dialogEl: HTMLDialogElement | null = null;

	const mountDialog: Attachment<HTMLDialogElement> = (dialog) => {
		dialogEl = dialog;
		if (!dialog.open) {
			dialog.showModal();
		}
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
		store.closeRevokeConfirm();
	}

	function handleConfirm(): void {
		if (dialogEl?.open) {
			dialogEl.close();
		}
		void store.confirmRevoke();
	}
</script>

{#if req}
	<dialog
		id="dlg-revoke-confirm"
		class={DIALOG_BASE}
		aria-labelledby="revoke-dlg-title"
		{@attach mountDialog}
		onclose={() => store.closeRevokeConfirm()}
	>
		<div class={DLG_HDR}>
			<span id="revoke-dlg-title">{req.title}</span>
		</div>
		<div class={DLG_BODY}>
			<p id="revoke-dlg-desc" class="m-0 text-slate-600 dark:text-zinc-400">
				{req.description}
			</p>
		</div>
		<div class={DLG_FTR}>
			<button
				id="btn-revoke-cancel"
				type="button"
				class={BTN_DEFAULT}
				onclick={closeDialog}
			>
				Cancel
			</button>
			<button
				id="btn-revoke-confirm"
				type="button"
				class={BTN_ROSE}
				disabled={store.isBusy('revoke-confirm')}
				onclick={handleConfirm}
			>
				Confirm Revoke
			</button>
		</div>
	</dialog>
{/if}
