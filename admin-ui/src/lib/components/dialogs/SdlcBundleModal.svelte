<script lang="ts">
	import { untrack } from 'svelte';
	import type { Attachment } from 'svelte/attachments';
	import type { AdminConsoleStore } from '../../state/console.svelte';
	import type { SdlcBundleStatusDto } from '../../types/admin';
	import {
		BADGE_EMERALD,
		BADGE_NEUTRAL,
		BADGE_ROSE,
		BADGE_TEAL,
		BTN_DEFAULT,
		BTN_TEAL,
		BTN_XS,
		BTN_XS_ICON,
		BTN_XS_TEAL,
		DIALOG_BASE,
		DLG_BODY,
		DLG_FTR,
		DLG_HDR,
		FIELD_LABEL,
		FORM_ERROR,
		HINT_TEXT,
		INPUT_BASE
	} from '../../ui/styles';

	type SdlcMode = 'builtin' | 'custom' | 'silentskip';

	let { store }: { store: AdminConsoleStore } = $props();

	let selectedMode = $state<SdlcMode>('builtin');
	let pathValue = $state('');
	let formError = $state<string | null>(null);
	let preview = $state<SdlcBundleStatusDto | null>(null);
	let testing = $state(false);
	let saving = $state(false);

	let builtInAvailable = $derived(Boolean(store.state?.host?.builtInSdlcPackAvailable));

	let statusBadgeClass = $derived(
		preview?.status === 'Linked' || preview?.status === 'BuiltIn'
			? BADGE_EMERALD
			: preview?.status === 'SilentSkip'
				? BADGE_NEUTRAL
				: BADGE_ROSE
	);

	let nodeBadgeClass = $derived(
		!preview?.directoryExists
			? BADGE_NEUTRAL
			: preview.nodeAvailable
				? BADGE_EMERALD
				: BADGE_ROSE
	);

	let nodeBadgeText = $derived(
		!preview?.directoryExists ? 'node: -' : `node: ${preview.nodeAvailable ? 'OK' : 'No'}`
	);

	let dialogEl: HTMLDialogElement | null = null;

	const mountDialog: Attachment<HTMLDialogElement> = (dialog) => {
		dialogEl = dialog;
		untrack(() => {
			const host = store.state?.host;
			const currentPath = host?.sdlcBundlePath ?? '';
			pathValue = currentPath;
			if (currentPath) {
				selectedMode = 'custom';
			} else if (host?.useBuiltInSdlcPack === true) {
				selectedMode = 'builtin';
			} else {
				selectedMode = 'silentskip';
			}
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
			let err: string | null;
			if (selectedMode === 'builtin') {
				err = await store.saveSdlcBundle('', true);
			} else if (selectedMode === 'silentskip') {
				err = await store.saveSdlcBundle('', false);
			} else {
				const trimmed = pathValue.trim();
				if (!trimmed) {
					formError = 'Enter a custom SDLC bundle path or select Built-In / SilentSkip.';
					return;
				}
				err = await store.saveSdlcBundle(trimmed, false);
			}

			if (err) {
				formError = err;
			} else if (dialogEl?.open) {
				dialogEl.close();
			}
		} finally {
			saving = false;
		}
	}

	const MODE_BTN_BASE =
		'flex flex-1 cursor-pointer flex-col items-start gap-0.5 rounded-md border px-2.5 py-2 text-left text-xs transition-colors';
	const MODE_BTN_ACTIVE =
		'border-teal-500 bg-teal-50/70 text-teal-900 dark:bg-teal-500/12 dark:text-teal-200';
	const MODE_BTN_IDLE =
		'border-slate-300 bg-white text-slate-700 hover:bg-slate-50 dark:border-zinc-700 dark:bg-obsidian-canvas dark:text-zinc-300 dark:hover:bg-obsidian-hover';
</script>

{#if store.sdlcModalOpen}
	<dialog
		id="dlg-sdlc-bundle"
		class={DIALOG_BASE}
		aria-labelledby="sdlc-dlg-title"
		{@attach mountDialog}
		onclose={() => store.closeSdlcModal()}
	>
		<form id="sdlc-form" method="dialog" novalidate onsubmit={handleSubmit}>
			<div class={DLG_HDR}>
				<span id="sdlc-dlg-title">Configure SDLC Guardrail Bundle</span>
				<button
					id="btn-sdlc-close-x"
					type="button"
					class={BTN_XS_ICON}
					aria-label="Close SDLC bundle modal"
					onclick={closeDialog}
				>
					&times;
				</button>
			</div>

			<div class={DLG_BODY}>
				<div class={HINT_TEXT}>
					Choose between Haspra&rsquo;s zero-Node built-in SDLC pack, a custom local
					<code class="font-mono">antigravity-custom-agents</code> /
					<code class="font-mono">~/.gemini</code> path, or <code class="font-mono">SilentSkip</code>.
					Changes apply live and persist to <code class="font-mono">config.json</code>.
				</div>

				{#if formError}
					<div id="sdlc-form-error" class={FORM_ERROR}>{formError}</div>
				{/if}

				<div class="grid grid-cols-1 gap-2 sm:grid-cols-3" role="radiogroup" aria-label="SDLC Pack Mode">
					{#if builtInAvailable}
						<button
							id="btn-sdlc-mode-builtin"
							type="button"
							role="radio"
							aria-checked={selectedMode === 'builtin'}
							class="{MODE_BTN_BASE} {selectedMode === 'builtin' ? MODE_BTN_ACTIVE : MODE_BTN_IDLE}"
							onclick={() => {
								selectedMode = 'builtin';
								formError = null;
								preview = null;
							}}
						>
							<span class="font-semibold">Built-In Pack</span>
							<span class="text-[11px] opacity-80">Zero Node.js &middot; Native C#</span>
						</button>
					{/if}
					<button
						id="btn-sdlc-mode-custom"
						type="button"
						role="radio"
						aria-checked={selectedMode === 'custom'}
						class="{MODE_BTN_BASE} {selectedMode === 'custom' ? MODE_BTN_ACTIVE : MODE_BTN_IDLE}"
						onclick={() => {
							selectedMode = 'custom';
							formError = null;
						}}
					>
						<span class="font-semibold">Custom Path</span>
						<span class="text-[11px] opacity-80">Local bundle / ~/.gemini</span>
					</button>
					<button
						id="btn-sdlc-mode-silentskip"
						type="button"
						role="radio"
						aria-checked={selectedMode === 'silentskip'}
						class="{MODE_BTN_BASE} {selectedMode === 'silentskip' ? MODE_BTN_ACTIVE : MODE_BTN_IDLE}"
						onclick={() => {
							selectedMode = 'silentskip';
							pathValue = '';
							formError = null;
							preview = null;
						}}
					>
						<span class="font-semibold">SilentSkip</span>
						<span class="text-[11px] opacity-80">Gate 1&ndash;5 core only</span>
					</button>
				</div>

				{#if selectedMode === 'builtin'}
					<div
						id="sdlc-builtin-summary"
						class="flex flex-col gap-1.5 rounded-md border border-teal-500/35 bg-teal-50/60 px-2.5 py-2 text-xs text-teal-900 dark:bg-teal-500/10 dark:text-teal-200"
					>
						<div class="flex items-center justify-between gap-2">
							<span class="font-semibold">Embedded SDLC Pack Active on Save</span>
							<span class={BADGE_EMERALD}>Zero Node.js</span>
						</div>
						<div class="flex flex-wrap gap-[5px]">
							<span class={BADGE_EMERALD}>guardrails: Native C#</span>
							<span class={BADGE_EMERALD}>verify-gate: Native C#</span>
							<span class={BADGE_TEAL}>11 agents</span>
							<span class={BADGE_TEAL}>4 rules</span>
							<span class={BADGE_TEAL}>5 skills</span>
						</div>
					</div>
				{:else if selectedMode === 'custom'}
					<div>
						<label class={FIELD_LABEL} for="sdlc-bundle-path">SDLC Bundle Directory Path</label>
						<input
							id="sdlc-bundle-path"
							type="text"
							class="{INPUT_BASE} w-full font-mono"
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
							class={BTN_XS}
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
							class={BTN_XS}
							disabled={testing}
							onclick={() => {
								pathValue = '';
								selectedMode = 'silentskip';
								void runTest();
							}}
						>
							Clear (SilentSkip)
						</button>
						<button
							id="btn-sdlc-test"
							type="button"
							class={BTN_XS_TEAL}
							disabled={testing}
							onclick={() => void runTest()}
						>
							Test Path
						</button>
					</div>

					{#if preview}
						<div
							id="sdlc-preview-box"
							class="flex min-w-0 max-w-full flex-col items-stretch gap-1.5 rounded-md border border-slate-200 bg-slate-50 px-2 py-1.5 text-xs dark:border-zinc-800 dark:bg-obsidian-canvas"
						>
							<div class="flex items-center justify-between gap-2">
								<span class="text-slate-600 dark:text-zinc-400">Validation Result</span>
								<span class={statusBadgeClass}>{preview.status || 'Unknown'}</span>
							</div>
							<div class="flex flex-wrap gap-[5px]">
								<span class={preview.hasGuardrailsScript ? BADGE_EMERALD : BADGE_NEUTRAL}>
									guardrails: {preview.hasGuardrailsScript ? 'OK' : 'No'}
								</span>
								<span class={preview.hasVerifyGateScript ? BADGE_EMERALD : BADGE_NEUTRAL}>
									verify-gate: {preview.hasVerifyGateScript ? 'OK' : 'No'}
								</span>
								<span class={nodeBadgeClass}>{nodeBadgeText}</span>
								<span class={preview.hasAgentsDir ? BADGE_TEAL : BADGE_NEUTRAL}>
									agents: {preview.hasAgentsDir ? 'OK' : 'No'}
								</span>
								<span class={preview.hasRulesDir ? BADGE_TEAL : BADGE_NEUTRAL}>
									rules: {preview.hasRulesDir ? 'OK' : 'No'}
								</span>
								<span class={preview.hasSkillsDir ? BADGE_TEAL : BADGE_NEUTRAL}>
									skills: {preview.hasSkillsDir ? 'OK' : 'No'}
								</span>
							</div>
							{#if preview.resolvedRootPath}
								<div class="{HINT_TEXT} truncate font-mono" title={preview.resolvedRootPath}>
									Resolved: {preview.resolvedRootPath}
								</div>
							{/if}
							{#if preview.warning}
								<div class="text-[11px] text-amber-800 dark:text-amber-400">{preview.warning}</div>
							{/if}
						</div>
					{/if}
				{:else}
					<div class="{HINT_TEXT} rounded-md border border-slate-200 bg-slate-50 px-2.5 py-2 dark:border-zinc-800 dark:bg-obsidian-canvas">
						SilentSkip keeps Gate 1&ndash;5 security boundaries active while disabling SDLC agent/rule/skill context loading.
					</div>
				{/if}
			</div>

			<div class={DLG_FTR}>
				<button
					id="btn-sdlc-cancel"
					type="button"
					class={BTN_DEFAULT}
					onclick={closeDialog}
				>
					Cancel
				</button>
				<button id="btn-sdlc-save" type="submit" class={BTN_TEAL} disabled={saving}>
					Save &amp; Apply
				</button>
			</div>
		</form>
	</dialog>
{/if}
