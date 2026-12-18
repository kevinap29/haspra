<script lang="ts">
	import { QUICKSTART_STEPS } from '$lib/i18n';
	import { appState } from '$lib/state.svelte';
</script>

<div class="section">
	<div class="container">
		<div class="section-head">
			<div class="section-kicker">{appState.t.qsKicker}</div>
			<h2 class="section-title">{appState.t.qsTitle}</h2>
			<p class="section-desc">{appState.t.qsDesc}</p>
		</div>

		<div class="steps-grid">
			{#each QUICKSTART_STEPS as step (step.num)}
				<div class={['step-card', { 'step-card-full': step.fullWidth }]}>
					<div style="display:flex; align-items:center; gap:10px;">
						<span class="step-num mono">{step.num}</span>
						<h3 class="gate-title">{step.title[appState.lang]}</h3>
					</div>

					<div class={{ 'step-cmds-grid': step.commands.length > 1 }}>
						{#each step.commands as item (item.cmd)}
							<div class="step-cmd-box">
								{#if step.commands.length > 1}
									<div class="step-cmd-label">{item.label[appState.lang]}</div>
								{/if}
								<div class="code-snippet">
									<code class="mono" style="white-space:nowrap;">{item.cmd}</code>
									<button
										type="button"
										class="btn btn-sm"
										aria-label="{appState.t.copyLabel}: {item.label[appState.lang]}"
										onclick={() => appState.copyText(item.cmd)}
									>
										{appState.t.copyLabel}
									</button>
								</div>
							</div>
						{/each}
					</div>

					<p class="gate-text">{step.note[appState.lang]}</p>
				</div>
			{/each}
		</div>
	</div>
</div>
