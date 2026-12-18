<script lang="ts">
	import { appState } from '$lib/state.svelte';
</script>

<div class="section">
	<div class="container">
		<div class="section-head">
			<div class="section-kicker">{appState.t.archKicker}</div>
			<h2 class="section-title">{appState.t.archTitle}</h2>
			<p class="section-desc">{appState.t.archDesc}</p>
		</div>

		<div class="arch-diagram">
			<div class="arch-node">
				<span class="pill pill-sky" style="align-self:flex-start;">{appState.t.nodeClientBadge}</span>
				<h3 style="margin:0; font-size:16px; font-weight:700;">{appState.t.nodeClientTitle}</h3>
				<p style="margin:0; font-size:13px; color:var(--text-secondary);">
					{appState.t.nodeClientDesc}
				</p>
				<div class="mono" style="font-size:11.5px; color:var(--text-muted); margin-top:auto;">
					https://haspra.example.com/mcp
				</div>
			</div>

			<div class="arch-connector">
				<span>HTTPS</span>
				<span style="font-size:18px;">→</span>
				<span class="mono" style="font-size:10px;">Cloudflare / Caddy</span>
			</div>

			<div class="arch-node public">
				<div style="display:flex; justify-content:space-between; align-items:center;">
					<span class="pill pill-teal mono">:5100</span>
					<span class="pill pill-emerald">{appState.t.nodePubBadge}</span>
				</div>
				<h3 style="margin:0; font-size:16px; font-weight:700;">{appState.t.nodePubTitle}</h3>
				<ul class="route-list mono">
					<li><span>/mcp</span><span class="pill pill-emerald">200</span></li>
					<li><span>/oauth/* &amp; /.well-known/*</span><span class="pill pill-emerald">200</span></li>
					<li><span>/healthz</span><span class="pill pill-emerald">200</span></li>
					<li><span>/admin/*</span><span class="pill pill-rose">404</span></li>
				</ul>
			</div>

			<div class="arch-wall">
				<span>⛔</span>
				<span>{appState.t.archWallLabel}</span>
			</div>

			<div class="arch-node isolated">
				<div style="display:flex; justify-content:space-between; align-items:center;">
					<span class="pill pill-amber mono">127.0.0.1:5101</span>
					<span class="pill pill-amber">{appState.t.nodeAdminBadge}</span>
				</div>
				<h3 style="margin:0; font-size:16px; font-weight:700;">{appState.t.nodeAdminTitle}</h3>
				<ul class="route-list mono">
					<li><span>Host allowlist</span><span class="pill pill-teal">Strict</span></li>
					<li><span>Zero CORS + Sec-Fetch-Site</span><span class="pill pill-teal">Active</span></li>
					<li><span>X-Haspra-Csrf + CSP nonce</span><span class="pill pill-teal">Per-boot</span></li>
					<li><span>SSE Live Audit &amp; Approvals</span><span class="pill pill-emerald">Local</span></li>
				</ul>
			</div>
		</div>
	</div>
</div>
