<script lang="ts">
	import { untrack } from 'svelte';
	import type { Attachment } from 'svelte/attachments';
	import type { AdminConsoleStore } from '../../state/console.svelte';

	let { store }: { store: AdminConsoleStore } = $props();

	let oauthAck = $state(false);
	let tokenAck = $state(false);

	let oauthData = $derived(store.oauthReveal);
	let tokenData = $derived(store.tokenReveal);

	let oauthDialogEl: HTMLDialogElement | null = null;
	let tokenDialogEl: HTMLDialogElement | null = null;

	const mountOAuthDialog: Attachment<HTMLDialogElement> = (dialog) => {
		oauthDialogEl = dialog;
		untrack(() => {
			oauthAck = false;
		});
		if (!dialog.open) {
			dialog.showModal();
		}
		return () => {
			if (dialog.open) {
				dialog.close();
			}
			if (oauthDialogEl === dialog) {
				oauthDialogEl = null;
			}
		};
	};

	const mountTokenDialog: Attachment<HTMLDialogElement> = (dialog) => {
		tokenDialogEl = dialog;
		untrack(() => {
			tokenAck = false;
		});
		if (!dialog.open) {
			dialog.showModal();
		}
		return () => {
			if (dialog.open) {
				dialog.close();
			}
			if (tokenDialogEl === dialog) {
				tokenDialogEl = null;
			}
		};
	};

	function closeOAuthDialog(): void {
		if (oauthDialogEl?.open) {
			oauthDialogEl.close();
		}
		store.closeOAuthReveal();
	}

	function closeTokenDialog(): void {
		if (tokenDialogEl?.open) {
			tokenDialogEl.close();
		}
		store.closeTokenReveal();
	}

	function copyFromInputId(value: string, inputId: string): void {
		const el = document.getElementById(inputId);
		void store.copyText(value, el instanceof HTMLInputElement ? el : null);
	}
</script>

{#if oauthData}
	<dialog
		id="dlg-oauth-reveal"
		aria-labelledby="oauth-reveal-title"
		{@attach mountOAuthDialog}
		oncancel={(e) => {
			if (!oauthAck) e.preventDefault();
		}}
		onclose={() => store.closeOAuthReveal()}
	>
		<div class="dlg-hdr">
			<span id="oauth-reveal-title">One-Time OAuth 2.1 Credentials</span>
			<span class="badge badge-amber">Shown Once</span>
		</div>
		<div class="dlg-body">
			<div class="hint-text">
				Copy these 3 fields into the Gemini Web <strong>Connect to an MCP server</strong> dialog. The
				client secret will never be shown again.
			</div>
			<div>
				<label class="field-label" for="reveal-oauth-url">MCP Server URL</label>
				<div class="flex gap-1.5">
					<input
						id="reveal-oauth-url"
						type="text"
						class="input mono flex-1"
						readonly
						value={oauthData.mcpEndpointUrl}
					/>
					<button
						id="btn-copy-reveal-url"
						type="button"
						class="btn btn-xs"
						onclick={() => copyFromInputId(oauthData.mcpEndpointUrl, 'reveal-oauth-url')}
					>
						Copy
					</button>
				</div>
			</div>
			<div>
				<label class="field-label" for="reveal-oauth-client-id">Client ID</label>
				<div class="flex gap-1.5">
					<input
						id="reveal-oauth-client-id"
						type="text"
						class="input mono flex-1"
						readonly
						value={oauthData.clientId}
					/>
					<button
						id="btn-copy-reveal-id"
						type="button"
						class="btn btn-xs"
						onclick={() => copyFromInputId(oauthData.clientId, 'reveal-oauth-client-id')}
					>
						Copy
					</button>
				</div>
			</div>
			<div>
				<label class="field-label" for="reveal-oauth-secret">Client secret</label>
				<div class="flex gap-1.5">
					<input
						id="reveal-oauth-secret"
						type="text"
						class="input mono flex-1"
						readonly
						value={oauthData.plaintextClientSecret}
					/>
					<button
						id="btn-copy-reveal-secret"
						type="button"
						class="btn btn-xs"
						onclick={() => copyFromInputId(oauthData.plaintextClientSecret, 'reveal-oauth-secret')}
					>
						Copy
					</button>
				</div>
			</div>
			<label class="mt-1 flex cursor-pointer items-center gap-2 text-xs">
				<input id="oauth-reveal-ack" type="checkbox" bind:checked={oauthAck} />
				<span>I have copied these credentials</span>
			</label>
		</div>
		<div class="dlg-ftr">
			<button
				id="btn-copy-reveal-all"
				type="button"
				class="btn"
				onclick={() => {
					const bundle = `MCP Server URL: ${oauthData.mcpEndpointUrl}\nClient ID: ${oauthData.clientId}\nClient secret: ${oauthData.plaintextClientSecret}`;
					void store.copyText(bundle);
				}}
			>
				Copy All
			</button>
			<button
				id="btn-oauth-reveal-close"
				type="button"
				class="btn btn-teal"
				disabled={!oauthAck}
				onclick={closeOAuthDialog}
			>
				Done
			</button>
		</div>
	</dialog>
{/if}

{#if tokenData}
	<dialog
		id="dlg-token-reveal"
		aria-labelledby="token-reveal-title"
		{@attach mountTokenDialog}
		oncancel={(e) => {
			if (!tokenAck) e.preventDefault();
		}}
		onclose={() => store.closeTokenReveal()}
	>
		<div class="dlg-hdr">
			<span id="token-reveal-title">One-Time Static Bearer Token (PAT)</span>
			<span class="badge badge-amber">Shown Once</span>
		</div>
		<div class="dlg-body">
			<div class="hint-text">
				Store this token securely for CLI, Cursor, or curl clients. Only its SHA-256 fingerprint is
				kept on disk.
			</div>
			<div>
				<label class="field-label" for="reveal-token-value">Bearer Token</label>
				<div class="flex gap-1.5">
					<input
						id="reveal-token-value"
						type="text"
						class="input mono flex-1"
						readonly
						value={tokenData.plaintextToken}
					/>
					<button
						id="btn-copy-reveal-token"
						type="button"
						class="btn btn-xs"
						onclick={() => copyFromInputId(tokenData.plaintextToken, 'reveal-token-value')}
					>
						Copy
					</button>
				</div>
			</div>
			<div>
				<label class="field-label" for="reveal-token-header">HTTP Header Snippet</label>
				<div class="flex gap-1.5">
					<input
						id="reveal-token-header"
						type="text"
						class="input mono flex-1"
						readonly
						value={tokenData.headerSnippet}
					/>
					<button
						id="btn-copy-reveal-header"
						type="button"
						class="btn btn-xs"
						onclick={() => copyFromInputId(tokenData.headerSnippet, 'reveal-token-header')}
					>
						Copy
					</button>
				</div>
			</div>
			<label class="mt-1 flex cursor-pointer items-center gap-2 text-xs">
				<input id="token-reveal-ack" type="checkbox" bind:checked={tokenAck} />
				<span>I have copied this token</span>
			</label>
		</div>
		<div class="dlg-ftr">
			<button
				id="btn-token-reveal-close"
				type="button"
				class="btn btn-teal"
				disabled={!tokenAck}
				onclick={closeTokenDialog}
			>
				Done
			</button>
		</div>
	</dialog>
{/if}
