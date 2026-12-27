<script lang="ts">
	import type { Attachment } from 'svelte/attachments';
	import { EXTERNAL_LINKS } from '#lib/constants.ts';
	import { appState } from '#lib/state.svelte.ts';
	import { BTN_KOFI, BTN_SM, BTN_SPONSORS, BTN_TRAKTEER, MODAL_DIALOG } from '#lib/ui/styles.ts';

	const modalDialog: Attachment<HTMLDialogElement> = (el) => {
		if (appState.supportOpen && !el.open) {
			el.showModal();
		} else if (!appState.supportOpen && el.open) {
			el.close();
		}

		return () => {
			if (el.open) {
				el.close();
			}
		};
	};

	function handleClose() {
		appState.supportOpen = false;
	}

	function handleBackdropClick(e: MouseEvent) {
		if (e.target === e.currentTarget) {
			appState.supportOpen = false;
		}
	}
</script>

<dialog
	{@attach modalDialog}
	class={MODAL_DIALOG}
	aria-labelledby="support-modal-title"
	onclose={handleClose}
	onclick={handleBackdropClick}
>
	<div
		class="flex items-center justify-between gap-3 border-b border-slate-200 px-4 py-3.5 dark:border-zinc-800"
	>
		<strong id="support-modal-title" class="text-sm font-bold text-slate-900 dark:text-zinc-100">
			{appState.t.supportModalTitle}
		</strong>
		<button
			type="button"
			class={BTN_SM}
			aria-label="Close Support Modal"
			onclick={() => (appState.supportOpen = false)}
		>
			<svg
				width="14"
				height="14"
				viewBox="0 0 24 24"
				fill="none"
				stroke="currentColor"
				stroke-width="2"
				stroke-linecap="round"
				stroke-linejoin="round"
				aria-hidden="true"
			>
				<path d="M18 6 6 18M6 6l12 12" />
			</svg>
		</button>
	</div>
	<div class="p-4 sm:p-5">
		<p class="m-0 mb-4 text-sm text-slate-600 dark:text-zinc-400">
			{appState.t.supportModalDesc}
		</p>
		<div class="flex flex-col gap-2.5">
			<a
				href={EXTERNAL_LINKS.githubSponsors}
				target="_blank"
				rel="noopener noreferrer"
				class="{BTN_SPONSORS} w-full justify-between px-4 py-2.5 text-left whitespace-normal"
			>
				<span>{appState.t.supGithubSponsors}</span>
				<svg
					width="14"
					height="14"
					viewBox="0 0 24 24"
					fill="none"
					stroke="currentColor"
					stroke-width="2"
					stroke-linecap="round"
					stroke-linejoin="round"
					class="shrink-0"
					aria-hidden="true"
				>
					<path d="M7 17 17 7M7 7h10v10" />
				</svg>
			</a>
			<a
				href={EXTERNAL_LINKS.kofi}
				target="_blank"
				rel="noopener noreferrer"
				class="{BTN_KOFI} w-full justify-between px-4 py-2.5 text-left whitespace-normal"
			>
				<span>{appState.t.supKofi}</span>
				<svg
					width="14"
					height="14"
					viewBox="0 0 24 24"
					fill="none"
					stroke="currentColor"
					stroke-width="2"
					stroke-linecap="round"
					stroke-linejoin="round"
					class="shrink-0"
					aria-hidden="true"
				>
					<path d="M7 17 17 7M7 7h10v10" />
				</svg>
			</a>
			<a
				href={EXTERNAL_LINKS.trakteer}
				target="_blank"
				rel="noopener noreferrer"
				class="{BTN_TRAKTEER} w-full justify-between px-4 py-2.5 text-left whitespace-normal"
			>
				<span>{appState.t.supTrakteer}</span>
				<svg
					width="14"
					height="14"
					viewBox="0 0 24 24"
					fill="none"
					stroke="currentColor"
					stroke-width="2"
					stroke-linecap="round"
					stroke-linejoin="round"
					class="shrink-0"
					aria-hidden="true"
				>
					<path d="M7 17 17 7M7 7h10v10" />
				</svg>
			</a>
		</div>
	</div>
</dialog>
