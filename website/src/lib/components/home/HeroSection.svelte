<script lang="ts">
	import { base } from '$app/paths';
	import { DEFAULT_DOC_SLUG, INSTALL_CMDS } from '$lib/constants';
	import { appState } from '$lib/state.svelte';

	type OsTab = 'win' | 'unix';
	type PreviewStatus = 'pending' | 'allowed' | 'rejected';

	let osTab = $state<OsTab>('win');
	let previewStatus = $state<PreviewStatus>('pending');

	let activeCmd = $derived(INSTALL_CMDS[osTab]);

	let statusPillClass = $derived(
		previewStatus === 'allowed'
			? 'pill pill-emerald tabular'
			: previewStatus === 'rejected'
				? 'pill pill-rose tabular'
				: 'pill pill-amber tabular'
	);

	let statusLabel = $derived(
		previewStatus === 'allowed'
			? appState.t.statusAllowed
			: previewStatus === 'rejected'
				? appState.t.statusRejected
				: appState.t.statusPending
	);
</script>

<div class="hero-wrap">
	<div class="container hero-grid">
		<div class="hero-copy">
			<span class="pill pill-teal pill-wrap">{appState.t.heroEyebrow}</span>
			<h1 class="hero-title">
				{appState.t.heroTitlePre}<span class="accent">{appState.t.heroTitleAccent}</span>
			</h1>
			<p class="hero-sub">{appState.t.heroSub}</p>

			<!-- OS Install Switcher -->
			<div class="install-box">
				<div class="install-tabs">
					<div class="install-tab-group" role="tablist" aria-label="Operating System Install Command">
						<button
							type="button"
							class={['install-tab', { active: osTab === 'win' }]}
							role="tab"
							aria-selected={osTab === 'win'}
							onclick={() => (osTab = 'win')}
						>
							Windows (PowerShell)
						</button>
						<button
							type="button"
							class={['install-tab', { active: osTab === 'unix' }]}
							role="tab"
							aria-selected={osTab === 'unix'}
							onclick={() => (osTab = 'unix')}
						>
							Linux / macOS
						</button>
					</div>
					<span class="pill pill-emerald">{appState.t.shaPill}</span>
				</div>
				<div class="install-cmd-row">
					<code class="install-cmd">{activeCmd}</code>
					<button
						type="button"
						class="btn btn-sm"
						aria-label="Copy install command"
						onclick={() => appState.copyText(activeCmd)}
					>
						{appState.t.copyLabel}
					</button>
				</div>
			</div>

			<div class="hero-ctas">
				<a href="{base}/demo/" class="btn btn-primary">{appState.t.heroDemoCta}</a>
				<a href="{base}/{appState.lang}/docs/{DEFAULT_DOC_SLUG}/" class="btn">
					{appState.t.heroDocsCta}
				</a>
			</div>
		</div>

		<!-- Interactive Mini Security Console Preview Card -->
		<div class="console-card" aria-label="Interactive Gate 4 Approval Preview">
			<div class="console-header">
				<div class="console-dots">
					<span class="dot" style="background:var(--rose-400);"></span>
					<span class="dot" style="background:var(--amber-400);"></span>
					<span class="dot" style="background:var(--emerald-400);"></span>
					<span class="mono console-title">
						127.0.0.1:5101 — Gate 4
					</span>
				</div>
				<span class={statusPillClass}>{statusLabel}</span>
			</div>

			<div class="console-body">
				<div class="console-meta">
					<div style="min-width:0; overflow-wrap:anywhere;">
						<div class="mono" style="font-weight:700; font-size:13px;">apply_edits</div>
						<div class="mono" style="font-size:11.5px; color:var(--text-muted);">
							my-app · src/Auth/TokenPolicy.cs
						</div>
					</div>
					<span class="pill pill-teal mono">SHA-256 pre-check</span>
				</div>

				<div class="diff-box" aria-label="Unified Diff Preview">
					<div class="diff-line ctx">@@ -18,4 +18,5 @@ public sealed class TokenPolicy</div>
					<div class="diff-line ctx">   public static TimeSpan AccessTtl =&gt; TimeSpan.FromMinutes(15);</div>
					<div class="diff-line del">-  public static bool RequirePkce =&gt; false;</div>
					<div class="diff-line add">+  public static bool RequirePkce =&gt; true;</div>
					<div class="diff-line add">+  public static bool EnforceLoopbackHost =&gt; true;</div>
				</div>

				<div class="console-actions">
					<div style="display:flex; gap:8px;">
						<button
							type="button"
							class="btn btn-primary btn-sm"
							disabled={previewStatus !== 'pending'}
							onclick={() => (previewStatus = 'allowed')}
						>
							{appState.t.approveOnce}
						</button>
						<button
							type="button"
							class="btn btn-sm"
							disabled={previewStatus !== 'pending'}
							onclick={() => (previewStatus = 'rejected')}
						>
							{appState.t.rejectBtn}
						</button>
					</div>
					<button
						type="button"
						class="footer-btn-link mono"
						style="font-size:11.5px;"
						onclick={() => (previewStatus = 'pending')}
					>
						{appState.t.resetPreview}
					</button>
				</div>
			</div>
		</div>
	</div>
</div>
