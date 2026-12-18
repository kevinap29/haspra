<script lang="ts">
	import { EXTERNAL_LINKS } from '$lib/constants';
	import { appState } from '$lib/state.svelte';

	let dialogEl: HTMLDialogElement | undefined = $state();

	$effect(() => {
		if (!dialogEl) return;
		if (appState.supportOpen && !dialogEl.open) {
			dialogEl.showModal();
		} else if (!appState.supportOpen && dialogEl.open) {
			dialogEl.close();
		}
	});

	function handleClose() {
		appState.supportOpen = false;
	}

	function handleBackdropClick(e: MouseEvent) {
		if (e.target === dialogEl) {
			appState.supportOpen = false;
		}
	}
</script>

<dialog
	bind:this={dialogEl}
	class="modal"
	aria-labelledby="support-modal-title"
	onclose={handleClose}
	onclick={handleBackdropClick}
>
	<div class="modal-head">
		<strong id="support-modal-title">{appState.t.supportModalTitle}</strong>
		<button
			type="button"
			class="btn btn-sm"
			aria-label="Close Support Modal"
			onclick={() => (appState.supportOpen = false)}
		>
			✕
		</button>
	</div>
	<div class="modal-body">
		<p style="margin:0 0 16px; color:var(--text-secondary); font-size:14px;">
			{appState.t.supportModalDesc}
		</p>
		<div style="display:flex; flex-direction:column; gap:10px;">
			<a
				href={EXTERNAL_LINKS.kofi}
				target="_blank"
				rel="noopener noreferrer"
				class="btn btn-kofi"
				style="justify-content:space-between; padding:11px 16px;"
			>
				<span>{appState.t.supKofi}</span>
				<span>↗</span>
			</a>
			<a
				href={EXTERNAL_LINKS.trakteer}
				target="_blank"
				rel="noopener noreferrer"
				class="btn btn-trakteer"
				style="justify-content:space-between; padding:11px 16px;"
			>
				<span>{appState.t.supTrakteer}</span>
				<span>↗</span>
			</a>
		</div>
	</div>
</dialog>
