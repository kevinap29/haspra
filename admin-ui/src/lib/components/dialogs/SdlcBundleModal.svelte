<script lang="ts">
	import { untrack } from 'svelte';
	import type { Attachment } from 'svelte/attachments';
	import type { AdminConsoleStore } from '../../state/console.svelte';
	import type { SdlcBundleStatusDto } from '../../types/admin';

	let { store }: { store: AdminConsoleStore } = $props();

	let pathValue = $state('');
	let formError = $state<string | null>(null);
	let preview = $state<SdlcBundleStatusDto | null>(null);
	let testing = $state(false);
	let saving = $state(false);

	let statusBadgeClass = $derived(
		preview?.status === 'Linked'
			? 'badge badge-emerald'
			: preview?.status === 'SilentSkip'
				? 'badge badge-neutral'
				: 'badge badge-rose'
	);

	let nodeBadgeClass = $derived(
		!preview?.directoryExists
			? 'badge badge-neutral'
			: preview.nodeAvailable
				? 'badge badge-emerald'
				: 'badge badge-rose'
	);

	let nodeBadgeText = $derived(
		!preview?.directoryExists ? 'node: -' : `node: ${preview.nodeAvailable ? 'OK' : 'No'}`
	);

	let dialogEl: HTMLDialogElement | null = null;

	const mountDialog: Attachment<HTMLDialogElement> = (dialog) => {
		dialogEl = dialog;
		untrack(() => {
			pathValue = store.state?.host?.sdlcBundlePath ?? '';
			formError = null;
			preview = null;
			testing = false;
			saving = false;
		});

		if (!dialog.open) {
			dialog.showModal();
		}
		dialog.querySelector<HTMLInputElement>('#sdlc-bundle-path')?.focus();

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
		store.closeSdlcModal();
	}

	async function runTest(): Promise<void> {
		if (testing) return;
		formError = null;
		testing = true;
		try {
			const res = await store.validateSdlcBundle(pathValue.trim());
			preview = res;
			if (!res.isValid && res.error) {
				formError = res.error;
			}
		} catch (err) {
			formError = err instanceof Error ? err.message : 'Failed to validate path';
		} finally {
			testing = false;
		}
	}

	async function handleSubmit(e: SubmitEvent): Promise<void> {
		e.preventDefault();
		if (saving) return;
		formError = null;
		saving = true;
		try {
			const err = await store.saveSdlcBundle(pathValue.trim());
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

{#if store.sdlcModalOpen}
	<dialog
		id="dlg-sdlc-bundle"
		aria-labelledby="sdlc-dlg-title"
		{@attach mountDialog}
		onclose={() => store.closeSdlcModal()}
	>
		<form id="sdlc-form" method="dialog" novalidate onsubmit={handleSubmit}>
			<div class="dlg-hdr">
				<span id="sdlc-dlg-title">Configure SDLC Guardrail Bundle</span>
				<button
					id="btn-sdlc-close-x"
					type="button"
					class="btn btn-xs btn-icon"
					aria-label="Close SDLC bundle modal"
					onclick={closeDialog}
				>
					&times;
				</button>
			</div>

			<div class="dlg-body">
				<div class="hint-text">
					Point Haspra to a local <code class="mono">antigravity-custom-agents</code> repo clone,
					<code class="mono">~/.gemini</code>, or leave blank for <code class="mono">SilentSkip</code>.
					Changes apply live and persist to <code class="mono">config.json</code>.
				</div>

				{#if formError}
					<div id="sdlc-form-error" class="form-error">{formError}</div>
				{/if}

				<div>
					<label class="field-label" for="sdlc-bundle-path">SDLC Bundle Directory Path</label>
					<input
						id="sdlc-bundle-path"
						type="text"
						class="input mono w-full"
						placeholder="e.g. C:\dev\antigravity-custom-agents or ~/.gemini"
						value={pathValue}
						oninput={(e) => {
							pathValue = e.currentTarget.value;
							formError = null;
							preview = null;
						}}
					/>
				</div>

				<div class="flex flex-wrap gap-1.5">
					<button
						id="btn-sdlc-use-gemini"
						type="button"
						class="btn btn-xs"
						disabled={testing}
						onclick={() => {
							pathValue = '~/.gemini';
							void runTest();
						}}
					>
						Use ~/.gemini
					</button>
					<button
						id="btn-sdlc-clear"
						type="button"
						class="btn btn-xs"
						disabled={testing}
						onclick={() => {
							pathValue = '';
							void runTest();
						}}
					>
						Clear (SilentSkip)
					</button>
					<button
						id="btn-sdlc-test"
						type="button"
						class="btn btn-xs btn-teal"
						disabled={testing}
						onclick={() => void runTest()}
					>
						Test Path
					</button>
				</div>

				{#if preview}
					<div
						id="sdlc-preview-box"
						class="kv-row"
						style="flex-direction:column;align-items:stretch;gap:6px;"
					>
						<div class="flex items-center justify-between gap-2">
							<span style="color:var(--text-secondary);">Validation Result</span>
							<span class={statusBadgeClass}>{preview.status || 'Unknown'}</span>
						</div>
						<div class="chips-wrap">
							<span class={preview.hasGuardrailsScript ? 'badge badge-emerald' : 'badge badge-neutral'}>
								guardrails: {preview.hasGuardrailsScript ? 'OK' : 'No'}
							</span>
							<span class={preview.hasVerifyGateScript ? 'badge badge-emerald' : 'badge badge-neutral'}>
								verify-gate: {preview.hasVerifyGateScript ? 'OK' : 'No'}
							</span>
							<span class={nodeBadgeClass}>{nodeBadgeText}</span>
							<span class={preview.hasAgentsDir ? 'badge badge-teal' : 'badge badge-neutral'}>
								agents: {preview.hasAgentsDir ? 'OK' : 'No'}
							</span>
							<span class={preview.hasRulesDir ? 'badge badge-teal' : 'badge badge-neutral'}>
								rules: {preview.hasRulesDir ? 'OK' : 'No'}
							</span>
							<span class={preview.hasSkillsDir ? 'badge badge-teal' : 'badge badge-neutral'}>
								skills: {preview.hasSkillsDir ? 'OK' : 'No'}
							</span>
						</div>
						{#if preview.resolvedRootPath}
							<div class="hint-text mono truncate" title={preview.resolvedRootPath}>
								Resolved: {preview.resolvedRootPath}
							</div>
						{/if}
						{#if preview.warning}
							<div class="hint-text sdlc-warning">{preview.warning}</div>
						{/if}
					</div>
				{/if}
			</div>

			<div class="dlg-ftr">
				<button
					id="btn-sdlc-cancel"
					type="button"
					class="btn"
					onclick={closeDialog}
				>
					Cancel
				</button>
				<button id="btn-sdlc-save" type="submit" class="btn btn-teal" disabled={saving}>
					Save &amp; Apply
				</button>
			</div>
		</form>
	</dialog>
{/if}
