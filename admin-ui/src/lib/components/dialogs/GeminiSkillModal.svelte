<script lang="ts">
	import { untrack } from 'svelte';
	import type { Attachment } from 'svelte/attachments';
	import type { AdminConsoleStore } from '../../state/console.svelte';

	let { store }: { store: AdminConsoleStore } = $props();

	let skillName = $derived(store.geminiSkillTemplate?.skillName || 'haspra-workspace-lead');
	let hasTemplate = $derived(Boolean(store.geminiSkillTemplate?.markdown?.trim()));
	let textareaValue = $derived(
		store.geminiSkillTemplate?.markdown ??
			(store.geminiSkillLoading ? 'Loading embedded skill template...' : '')
	);

	let dialogEl: HTMLDialogElement | null = null;

	const mountDialog: Attachment<HTMLDialogElement> = (dialog) => {
		dialogEl = dialog;
		if (!dialog.open) {
			dialog.showModal();
		}
		untrack(() => {
			if (store.geminiSkillHighlightOnOpen) {
				const textarea = dialog.querySelector<HTMLTextAreaElement>('#gemini-skill-markdown');
				if (textarea) {
					textarea.focus();
					textarea.select();
				}
				store.geminiSkillHighlightOnOpen = false;
			}
		});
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
		store.closeGeminiSkillModal();
	}

	function handleCopyModal(): void {
		const md = store.geminiSkillTemplate?.markdown;
		if (!md?.trim()) return;
		const el = document.getElementById('gemini-skill-markdown');
		void store.copyText(md, el instanceof HTMLTextAreaElement ? el : null);
	}
</script>

{#if store.geminiSkillModalOpen}
	<dialog
		id="dlg-gemini-skill"
		aria-labelledby="gemini-skill-dlg-title"
		{@attach mountDialog}
		onclose={() => store.closeGeminiSkillModal()}
	>
		<div class="dlg-hdr">
			<div class="flex min-w-0 items-center gap-2">
				<span id="gemini-skill-dlg-title">Gemini Web Skill Template</span>
				<span id="gemini-skill-name" class="badge badge-teal mono">{skillName}</span>
			</div>
			<button
				id="btn-gemini-skill-close-x"
				type="button"
				class="btn btn-xs btn-icon"
				aria-label="Close Gemini Web skill modal"
				onclick={closeDialog}
			>
				&times;
			</button>
		</div>
		<div class="dlg-body">
			<div class="hint-text">
				Paste this bundle-agnostic skill into <strong>Gemini Web &rarr; Skills</strong> so
				<code class="mono">@Haspra</code> automatically discovers workspaces, checks
				<code class="mono">load_sdlc_context(category="catalog")</code> (or falls back to repo docs in
				<code class="mono">SilentSkip</code>), and follows Gate 1&ndash;5 guardrails.
			</div>
			<div>
				<label class="field-label" for="gemini-skill-markdown">
					Canonical Skill Markdown (Offline Embedded)
				</label>
				<textarea
					id="gemini-skill-markdown"
					class="input mono skill-textarea"
					rows="14"
					readonly
					aria-label="Gemini Web skill template markdown"
					value={textareaValue}
				></textarea>
			</div>
		</div>
		<div class="dlg-ftr">
			<button
				id="btn-gemini-skill-close"
				type="button"
				class="btn"
				onclick={closeDialog}
			>
				Close
			</button>
			<button
				id="btn-copy-gemini-skill-modal"
				type="button"
				class="btn btn-teal"
				disabled={!hasTemplate}
				onclick={handleCopyModal}
			>
				Copy Template
			</button>
		</div>
	</dialog>
{/if}
