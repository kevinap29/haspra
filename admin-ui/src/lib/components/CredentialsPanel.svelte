<script lang="ts">
	import type { AdminConsoleStore } from '../state/console.svelte';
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
</script>

<div class="creds-grid">
	<!-- Gemini Web OAuth 2.1 Connector Card -->
	<div class="cred-card">
		<div class="ws-card-hdr">
			<div>
				<h3 class="section-title">Gemini Web OAuth 2.1 Connector (:5100)</h3>
				<div class="hint-text">Built-in OAuth 2.1 + PKCE S256 with Local Dashboard Consent</div>
			</div>
			<span id="oauth-sessions-badge" class="badge badge-teal tabular">
				Active Sessions: {store.state ? oauthSessionsCount : '...'}
			</span>
		</div>

		<div class="kv-row">
			<span style="color:var(--text-secondary);">MCP Server URL</span>
			<div class="flex min-w-0 items-center gap-1.5">
				<span id="oauth-mcp-url" class="mono truncate">{mcpUrl}</span>
				<button
					id="btn-copy-mcp-url"
					type="button"
					class="btn btn-xs"
					onclick={() => {
						if (mcpUrl && mcpUrl !== '-') void store.copyText(mcpUrl);
					}}
				>
					Copy
				</button>
			</div>
		</div>

		<div class="kv-row">
			<span style="color:var(--text-secondary);">OAuth Client ID</span>
			<div class="flex min-w-0 items-center gap-1.5">
				<span id="oauth-client-id" class="mono truncate">{oauthClientId}</span>
				<button
					id="btn-copy-client-id"
					type="button"
					class="btn btn-xs"
					onclick={() => {
						if (oauthClientId && oauthClientId !== '-') void store.copyText(oauthClientId);
					}}
				>
					Copy
				</button>
			</div>
		</div>

		<div class="kv-row">
			<span style="color:var(--text-secondary);">Client Secret Fingerprint</span>
			<span id="oauth-secret-fp" class="mono">{oauthSecretFp}</span>
		</div>

		<div class="kv-row">
			<span style="color:var(--text-secondary);">Token Policy &amp; Consent</span>
			<span id="oauth-token-policy" class="mono">{oauthTokenPolicy}</span>
		</div>

		<div class="kv-row">
			<span style="color:var(--text-secondary);">Gemini Web Skill (Recommended)</span>
			<div class="flex min-w-0 items-center gap-1.5">
				<span class="mono truncate">haspra-workspace-lead.md</span>
				<button
					id="btn-copy-gemini-skill"
					type="button"
					class="btn btn-xs btn-teal"
					disabled={store.isBusy('copy-gemini-skill')}
					onclick={() => store.copyGeminiSkillDirect()}
				>
					{store.isBusy('copy-gemini-skill') ? 'Loading...' : 'Copy Skill'}
				</button>
				<button
					id="btn-preview-gemini-skill"
					type="button"
					class="btn btn-xs"
					disabled={store.isBusy('preview-gemini-skill')}
					onclick={() => store.previewGeminiSkill()}
				>
					Preview
				</button>
			</div>
		</div>

		{#if oauthGraceRemMs > 0}
			<div id="oauth-grace-box" class="grace-box">
				<span>
					Previous secret grace window:
					<strong id="oauth-grace-timer" class="mono tabular">{formatCountdown(oauthGraceRemMs)}</strong>
				</span>
				<button
					id="btn-oauth-revoke-prev"
					type="button"
					class="btn btn-xs btn-rose-outline"
					disabled={store.isBusy('oauth-revoke-prev')}
					onclick={() => store.revokePreviousOAuthSecret()}
				>
					Revoke Previous Now
				</button>
			</div>
		{/if}

		<div class="mt-0.5 flex flex-wrap gap-1.5">
			<button
				id="btn-oauth-rotate-grace"
				type="button"
				class="btn btn-teal"
				disabled={store.isBusy('oauth-rotate-grace')}
				onclick={() => store.rotateOAuthSecretGrace()}
			>
				Rotate Client Secret (10m Grace)
			</button>
			<button
				id="btn-oauth-revoke-now"
				type="button"
				class="btn btn-rose-outline"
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
				class="btn btn-rose"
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
	<div class="cred-card">
		<div class="ws-card-hdr">
			<div>
				<h3 class="section-title">Static Bearer Token (PAT &mdash; CLI / Cursor / curl)</h3>
				<div class="hint-text">256-bit opaque bearer token protected by OS secret storage</div>
			</div>
			<span class="badge badge-neutral">FixedTimeEquals</span>
		</div>

		<div class="kv-row">
			<span style="color:var(--text-secondary);">Active Token Fingerprint</span>
			<span id="token-fp" class="mono">{ts?.activeFingerprint || '-'}</span>
		</div>

		<div class="kv-row">
			<span style="color:var(--text-secondary);">Storage</span>
			<span id="token-storage" class="mono">{ts?.storageKind || '-'}</span>
		</div>

		<div class="kv-row">
			<span style="color:var(--text-secondary);">Created</span>
			<span id="token-created" class="mono tabular">{ts ? formatDateTime(ts.createdUtc) : '-'}</span>
		</div>

		<div class="kv-row">
			<span style="color:var(--text-secondary);">Last Used</span>
			<span id="token-last-used" class="mono tabular">
				{ts ? formatDateTime(ts.lastUsedUtc) : '-'}
			</span>
		</div>

		{#if tokenGraceRemMs > 0}
			<div id="token-grace-box" class="grace-box">
				<span>
					Previous token grace window:
					<strong id="token-grace-timer" class="mono tabular">{formatCountdown(tokenGraceRemMs)}</strong>
				</span>
				<button
					id="btn-token-revoke-prev"
					type="button"
					class="btn btn-xs btn-rose-outline"
					disabled={store.isBusy('token-revoke-prev')}
					onclick={() => store.revokePreviousToken()}
				>
					Revoke Previous Now
				</button>
			</div>
		{/if}

		<div class="mt-0.5 flex flex-wrap gap-1.5">
			<button
				id="btn-token-rotate-grace"
				type="button"
				class="btn btn-teal"
				disabled={store.isBusy('token-rotate-grace')}
				onclick={() => store.rotateTokenGrace()}
			>
				Rotate Token (10m Grace)
			</button>
			<button
				id="btn-token-revoke-now"
				type="button"
				class="btn btn-rose-outline"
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
