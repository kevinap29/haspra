<script lang="ts">
	import type { AdminConsoleStore } from '../state/console.svelte';
	import {
		BADGE_NEUTRAL,
		BADGE_TEAL,
		BTN_ROSE,
		BTN_ROSE_OUTLINE,
		BTN_TEAL,
		BTN_XS,
		BTN_XS_ROSE_OUTLINE,
		BTN_XS_TEAL,
		HINT_TEXT,
		KV_ROW,
		SECTION_TITLE
	} from '../ui/styles';
	import { formatCountdown, formatDateTime, getOAuthStatus } from '../utils/format';

	let { store }: { store: AdminConsoleStore } = $props();

	let host = $derived(store.state?.host);
	let ts = $derived(store.state?.tokenStatus);
	let oauth = $derived(getOAuthStatus(ts));

	let mcpUrl = $derived(host?.mcpPublicUrl || '-');
	let oauthClientId = $derived(oauth?.clientId || '-');
	let oauthSecretFp = $derived(oauth?.clientSecretFingerprint || '-');
	let oauthSessionsCount = $derived(oauth?.activeSessionsCount ?? 0);
	let oauthTokenPolicy = $derived.by(() => {
		if (!oauth) return '-';
		const accessH = oauth.accessTokenTtlHours ?? 24;
		const refreshD = oauth.refreshTokenTtlDays ?? 30;
		const adminPort = host?.adminPort ?? 5101;
		return `Access ${accessH}h \u00B7 Refresh ${refreshD}d \u00B7 Local (:${adminPort})`;
	});

	let oauthGraceRemMs = $derived(
		oauth?.previousClientSecretExpiresUtc
			? Math.max(0, new Date(oauth.previousClientSecretExpiresUtc).getTime() - store.nowMs)
			: 0
	);
	let tokenGraceRemMs = $derived(
		ts?.previousExpiresUtc
			? Math.max(0, new Date(ts.previousExpiresUtc).getTime() - store.nowMs)
			: 0
	);

	const CRED_CARD =
		'flex min-w-0 max-w-full flex-col gap-2.5 rounded-[10px] border border-slate-200 bg-white p-3.5 dark:border-zinc-800 dark:bg-obsidian-surface';
	const KV_KEY = 'shrink-0 text-slate-600 dark:text-zinc-400';
	const KV_VAL_GROUP =
		'flex min-w-0 max-w-full items-center gap-1.5 max-[520px]:w-full max-[520px]:justify-between';
	const GRACE_BOX =
		'flex flex-wrap items-center justify-between gap-2 rounded-md border border-amber-500/40 bg-amber-500/12 px-2.5 py-2 text-xs text-amber-800 dark:text-amber-400';
	const ACTIONS_ROW =
		'mt-0.5 flex flex-wrap gap-1.5 [&>button]:max-[480px]:max-w-full [&>button]:max-[480px]:text-center [&>button]:max-[480px]:whitespace-normal';
</script>

<div class="grid grid-cols-1 gap-3 xl:grid-cols-2 [&>*]:min-w-0">
	<!-- Gemini Web OAuth 2.1 Connector Card -->
	<div class={CRED_CARD}>
		<div class="flex flex-wrap items-center justify-between gap-x-2 gap-y-1.5">
			<div class="min-w-0">
				<h3 class={SECTION_TITLE}>Gemini Web OAuth 2.1 Connector (:5100)</h3>
				<div class={HINT_TEXT}>Built-in OAuth 2.1 + PKCE S256 with Local Dashboard Consent</div>
			</div>
			<span id="oauth-sessions-badge" class="{BADGE_TEAL} tabular-nums">
				Active Sessions: {store.state ? oauthSessionsCount : '...'}
			</span>
		</div>

		<div class={KV_ROW}>
			<span class={KV_KEY}>MCP Server URL</span>
			<div class={KV_VAL_GROUP}>
				<span id="oauth-mcp-url" class="min-w-0 flex-1 truncate font-mono">{mcpUrl}</span>
				<button
					id="btn-copy-mcp-url"
					type="button"
					class={BTN_XS}
					onclick={() => {
						if (mcpUrl && mcpUrl !== '-') void store.copyText(mcpUrl);
					}}
				>
					Copy
				</button>
			</div>
		</div>

		<div class={KV_ROW}>
			<span class={KV_KEY}>OAuth Client ID</span>
			<div class={KV_VAL_GROUP}>
				<span id="oauth-client-id" class="min-w-0 flex-1 truncate font-mono">{oauthClientId}</span>
				<button
					id="btn-copy-client-id"
					type="button"
					class={BTN_XS}
					onclick={() => {
						if (oauthClientId && oauthClientId !== '-') void store.copyText(oauthClientId);
					}}
				>
					Copy
				</button>
			</div>
		</div>

		<div class={KV_ROW}>
			<span class={KV_KEY}>Client Secret Fingerprint</span>
			<span id="oauth-secret-fp" class="font-mono max-[520px]:[overflow-wrap:anywhere]">{oauthSecretFp}</span>
		</div>

		<div class={KV_ROW}>
			<span class={KV_KEY}>Token Policy &amp; Consent</span>
			<span id="oauth-token-policy" class="font-mono max-[520px]:[overflow-wrap:anywhere]">{oauthTokenPolicy}</span>
		</div>

		<div class={KV_ROW}>
			<span class={KV_KEY}>Gemini Web Skill (Recommended)</span>
			<div class={KV_VAL_GROUP}>
				<span class="min-w-0 flex-1 truncate font-mono">haspra-workspace-lead.md</span>
				<button
					id="btn-copy-gemini-skill"
					type="button"
					class={BTN_XS_TEAL}
					disabled={store.isBusy('copy-gemini-skill')}
					onclick={() => store.copyGeminiSkillDirect()}
				>
					{store.isBusy('copy-gemini-skill') ? 'Loading...' : 'Copy Skill'}
				</button>
				<button
					id="btn-preview-gemini-skill"
					type="button"
					class={BTN_XS}
					disabled={store.isBusy('preview-gemini-skill')}
					onclick={() => store.previewGeminiSkill()}
				>
					Preview
				</button>
			</div>
		</div>

		{#if oauthGraceRemMs > 0}
			<div id="oauth-grace-box" class={GRACE_BOX}>
				<span>
					Previous secret grace window:
					<strong id="oauth-grace-timer" class="font-mono tabular-nums"
						>{formatCountdown(oauthGraceRemMs)}</strong
					>
				</span>
				<button
					id="btn-oauth-revoke-prev"
					type="button"
					class={BTN_XS_ROSE_OUTLINE}
					disabled={store.isBusy('oauth-revoke-prev')}
					onclick={() => store.revokePreviousOAuthSecret()}
				>
					Revoke Previous Now
				</button>
			</div>
		{/if}

		<div class={ACTIONS_ROW}>
			<button
				id="btn-oauth-rotate-grace"
				type="button"
				class={BTN_TEAL}
				disabled={store.isBusy('oauth-rotate-grace')}
				onclick={() => store.rotateOAuthSecretGrace()}
			>
				Rotate Client Secret (10m Grace)
			</button>
			<button
				id="btn-oauth-revoke-now"
				type="button"
				class={BTN_ROSE_OUTLINE}
				onclick={() =>
					store.openRevokeConfirm({
						action: 'oauth_secret_now',
						title: 'Immediate Revoke OAuth Client Secret',
						description:
							'Immediately invalidates the current OAuth client secret and generates a new one. Existing active sessions remain valid until revoked.'
					})}
			>
				Immediate Revoke Secret
			</button>
			<button
				id="btn-oauth-revoke-sessions"
				type="button"
				class={BTN_ROSE}
				onclick={() =>
					store.openRevokeConfirm({
						action: 'oauth_sessions',
						title: 'Revoke All OAuth 2.1 Sessions',
						description:
							'Immediately invalidates all active OAuth access tokens (24h) and refresh tokens (30d). Connected OAuth MCP clients will need to re-authorize.'
					})}
			>
				Revoke OAuth Sessions
			</button>
		</div>
	</div>

	<!-- Static Bearer Token (PAT) Card -->
	<div class={CRED_CARD}>
		<div class="flex flex-wrap items-center justify-between gap-x-2 gap-y-1.5">
			<div class="min-w-0">
				<h3 class={SECTION_TITLE}>Static Bearer Token (PAT &mdash; CLI / Cursor / curl)</h3>
				<div class={HINT_TEXT}>256-bit opaque bearer token protected by OS secret storage</div>
			</div>
			<span class={BADGE_NEUTRAL}>FixedTimeEquals</span>
		</div>

		<div class={KV_ROW}>
			<span class={KV_KEY}>Active Token Fingerprint</span>
			<span id="token-fp" class="font-mono max-[520px]:[overflow-wrap:anywhere]">{ts?.activeFingerprint || '-'}</span>
		</div>

		<div class={KV_ROW}>
			<span class={KV_KEY}>Storage</span>
			<span id="token-storage" class="font-mono max-[520px]:[overflow-wrap:anywhere]">{ts?.storageKind || '-'}</span>
		</div>

		<div class={KV_ROW}>
			<span class={KV_KEY}>Created</span>
			<span id="token-created" class="font-mono tabular-nums">{ts ? formatDateTime(ts.createdUtc) : '-'}</span>
		</div>

		<div class={KV_ROW}>
			<span class={KV_KEY}>Last Used</span>
			<span id="token-last-used" class="font-mono tabular-nums">
				{ts ? formatDateTime(ts.lastUsedUtc) : '-'}
			</span>
		</div>

		{#if tokenGraceRemMs > 0}
			<div id="token-grace-box" class={GRACE_BOX}>
				<span>
					Previous token grace window:
					<strong id="token-grace-timer" class="font-mono tabular-nums"
						>{formatCountdown(tokenGraceRemMs)}</strong
					>
				</span>
				<button
					id="btn-token-revoke-prev"
					type="button"
					class={BTN_XS_ROSE_OUTLINE}
					disabled={store.isBusy('token-revoke-prev')}
					onclick={() => store.revokePreviousToken()}
				>
					Revoke Previous Now
				</button>
			</div>
		{/if}

		<div class={ACTIONS_ROW}>
			<button
				id="btn-token-rotate-grace"
				type="button"
				class={BTN_TEAL}
				disabled={store.isBusy('token-rotate-grace')}
				onclick={() => store.rotateTokenGrace()}
			>
				Rotate Token (10m Grace)
			</button>
			<button
				id="btn-token-revoke-now"
				type="button"
				class={BTN_ROSE_OUTLINE}
				onclick={() =>
					store.openRevokeConfirm({
						action: 'pat_now',
						title: 'Immediate Revoke & Rotate Static Token',
						description:
							'Immediately invalidates the current Static PAT (401 Unauthorized) and issues a new 256-bit bearer token.'
					})}
			>
				Immediate Revoke &amp; Rotate
			</button>
		</div>
	</div>
</div>
