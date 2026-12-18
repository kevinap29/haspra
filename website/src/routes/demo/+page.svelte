<script lang="ts">
	import { base } from '$app/paths';
	import SeoHead from '$lib/components/SeoHead.svelte';
	import { buildWebApplicationJsonLd } from '$lib/seo';
	import { appState } from '$lib/state.svelte';

	const demoJsonLd = buildWebApplicationJsonLd();
</script>

<SeoHead
	title={appState.t.pageTitleDemo}
	description={appState.t.demoDesc}
	canonicalPath="/demo/"
	lang={appState.lang}
	type="website"
	jsonLd={demoJsonLd}
/>

<section class="demo-section">
	<div class="container">
		<div class="demo-bar">
			<div class="demo-bar-copy">
				<div style="display:flex; align-items:center; gap:8px; margin-bottom:4px; flex-wrap:wrap;">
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
				class="btn btn-primary demo-fullscreen-btn"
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
