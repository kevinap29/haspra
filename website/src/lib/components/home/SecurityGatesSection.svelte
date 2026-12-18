<script lang="ts">
	import { GATES_DATA } from '$lib/i18n';
	import { appState } from '$lib/state.svelte';
</script>

<div class="section">
	<div class="container">
		<div class="section-head">
			<div class="section-kicker">{appState.t.gatesKicker}</div>
			<h2 class="section-title">{appState.t.gatesTitle}</h2>
			<p class="section-desc">{appState.t.gatesDesc}</p>
		</div>

		<div class="bento-grid">
			{#each GATES_DATA as gate (gate.badge)}
				<div class="gate-card {gate.span}">
					<span class="pill {gate.tone} mono" style="align-self:flex-start;">{gate.badge}</span>
					<h3 class="gate-title">{gate.title[appState.lang]}</h3>
					<p class="gate-text">{gate.text[appState.lang]}</p>
				</div>
			{/each}
		</div>
	</div>
</div>
