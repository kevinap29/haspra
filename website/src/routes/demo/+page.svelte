<script lang="ts">
	import { base } from '$app/paths';
	import { appState } from '$lib/state.svelte';
</script>

<svelte:head>
	<title>{appState.t.pageTitleDemo}</title>
	<meta name="description" content={appState.t.demoDesc} />
</svelte:head>

<section class="demo-section">
	<div class="container">
		<div class="demo-bar">
			<div>
				<div style="display:flex; align-items:center; gap:8px; margin-bottom:4px;">
					<span class="pill pill-teal">{appState.t.demoBadge}</span>
					<span class="mono" style="font-size:12px; color:var(--text-muted);">demo.html</span>
				</div>
				<h1 style="margin:0 0 4px; font-size:20px; font-weight:700;">{appState.t.demoTitle}</h1>
				<p style="margin:0; font-size:13.5px; color:var(--text-secondary);">
					{appState.t.demoDesc}
				</p>
			</div>
			<a
				href="{base}/demo.html"
				target="_blank"
				rel="noopener noreferrer"
				class="btn btn-primary"
			>
				{appState.t.demoFullscreen}
			</a>
		</div>

		<div class="browser-frame">
			<div class="browser-chrome">
				<div class="console-dots">
					<span class="dot" style="background:var(--rose-400);"></span>
					<span class="dot" style="background:var(--amber-400);"></span>
					<span class="dot" style="background:var(--emerald-400);"></span>
				</div>
				<div class="browser-url">http://127.0.0.1:5101/ — Localhost-Only Console</div>
				<span class="pill pill-emerald mono">MOCK MODE</span>
			</div>
			<iframe
				class="demo-iframe"
				src="{base}/demo.html"
				title="Haspra Admin Dashboard Interactive Simulator"
			></iframe>
			<div class="demo-hint">
				<span>{appState.t.demoFallback}</span>
				<a
					href="{base}/demo.html"
					target="_blank"
					rel="noopener noreferrer"
					class="mono"
					style="color:var(--teal-400);"
				>
					demo.html ↗
				</a>
			</div>
		</div>
	</div>
</section>
