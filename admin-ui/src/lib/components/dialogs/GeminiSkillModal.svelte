<script lang="ts">
	import { untrack } from 'svelte';
	import type { Attachment } from 'svelte/attachments';
	import type { AdminConsoleStore } from '../../state/console.svelte';
	import {
		BADGE_TEAL,
		BTN_DEFAULT,
		BTN_TEAL,
		BTN_XS_ICON,
		DIALOG_WIDE,
		DLG_BODY,
		DLG_FTR,
		DLG_HDR,
		FIELD_LABEL,
		HINT_TEXT,
		INPUT_BASE
	} from '../../ui/styles';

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
		class={DIALOG_WIDE}
		aria-labelledby="gemini-skill-dlg-title"
		{@attach mountDialog}
		onclose={() => store.closeGeminiSkillModal()}
	>
		<div class={DLG_HDR}>
			<div class="flex min-w-0 items-center gap-2">
				<span id="gemini-skill-dlg-title">Gemini Web Skill Template</span>
				<span id="gemini-skill-name" class="{BADGE_TEAL} font-mono">{skillName}</span>
			</div>
			<button
				id="btn-gemini-skill-close-x"
				type="button"
				class={BTN_XS_ICON}
				aria-label="Close Gemini Web skill modal"
				onclick={closeDialog}
			>
				&times;
			</button>
		</div>
		<div class={DLG_BODY}>
			<div class={HINT_TEXT}>
				Paste this bundle-agnostic skill into <strong>Gemini Web &rarr; Skills</strong> so
				<code class="font-mono">@Haspra</code> automatically discovers workspaces, checks
				<code class="font-mono">load_sdlc_context(category="catalog")</code> (or falls back to repo docs in
				<code class="font-mono">SilentSkip</code>), and follows Gate 1&ndash;5 guardrails.
			</div>
			<div>
				<label class={FIELD_LABEL} for="gemini-skill-markdown">
					Canonical Skill Markdown (Offline Embedded)
				</label>
				<textarea
					id="gemini-skill-markdown"
					class="{INPUT_BASE} min-h-60 w-full resize-y overflow-x-auto font-mono text-[11.5px] leading-[1.45] whitespace-pre [overflow-wrap:normal]"
					rows="14"
					readonly
					aria-label="Gemini Web skill template markdown"
					value={textareaValue}
				></textarea>
			</div>
		</div>
		<div class={DLG_FTR}>
			<button
				id="btn-gemini-skill-close"
				type="button"
				class={BTN_DEFAULT}
				onclick={closeDialog}
			>
				Close
			</button>
			<button
				id="btn-copy-gemini-skill-modal"
				type="button"
				class={BTN_TEAL}
				disabled={!hasTemplate}
				onclick={handleCopyModal}
			>
				Copy Template
			</button>
		</div>
	</dialog>
{/if}
