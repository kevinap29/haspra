<script lang="ts">
	import { EXTERNAL_LINKS } from '$lib/constants';
	import { appState } from '$lib/state.svelte';
</script>

<div class="section" style="border-bottom:none;">
	<div class="container">
		<div class="support-card">
			<div style="max-width:620px; min-width:0;">
				<span class="pill pill-teal pill-wrap" style="margin-bottom:10px;">
					{appState.t.supKicker}
				</span>
				<h2 style="margin:0 0 10px; font-size:24px; font-weight:700;">{appState.t.supTitle}</h2>
				<p style="margin:0; color:var(--text-secondary); font-size:14.5px;">
					{appState.t.supDesc}
				</p>
			</div>
			<div class="support-actions">
				<a
					href={EXTERNAL_LINKS.kofi}
					target="_blank"
					rel="noopener noreferrer"
					class="btn btn-kofi"
				>
					☕ <span>{appState.t.supKofi}</span>
				</a>
				<a
					href={EXTERNAL_LINKS.trakteer}
					target="_blank"
					rel="noopener noreferrer"
					class="btn btn-trakteer"
				>
					♥ <span>{appState.t.supTrakteer}</span>
				</a>
			</div>
		</div>
	</div>
</div>
