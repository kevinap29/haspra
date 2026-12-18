<script lang="ts">
	import { TOOLS_DATA, type ToolCategory } from '$lib/i18n';
	import { appState } from '$lib/state.svelte';

	let filter = $state<ToolCategory>('all');

	let filteredTools = $derived(
		filter === 'all' ? TOOLS_DATA : TOOLS_DATA.filter((item) => item.cat === filter)
	);
</script>

<div class="section">
	<div class="container">
		<div class="section-head">
			<div class="section-kicker">{appState.t.toolsKicker}</div>
			<h2 class="section-title">{appState.t.toolsTitle}</h2>
			<p class="section-desc">{appState.t.toolsDesc}</p>
		</div>

		<div class="filter-bar" role="tablist" aria-label="Filter MCP Tools">
			<button
				type="button"
				class={['filter-btn', { active: filter === 'all' }]}
				role="tab"
				aria-selected={filter === 'all'}
				onclick={() => (filter = 'all')}
			>
				{appState.t.filterAll}
			</button>
			<button
				type="button"
				class={['filter-btn', { active: filter === 'read' }]}
				role="tab"
				aria-selected={filter === 'read'}
				onclick={() => (filter = 'read')}
			>
				{appState.t.filterRead}
			</button>
			<button
				type="button"
				class={['filter-btn', { active: filter === 'write' }]}
				role="tab"
				aria-selected={filter === 'write'}
				onclick={() => (filter = 'write')}
			>
				{appState.t.filterWrite}
			</button>
			<button
				type="button"
				class={['filter-btn', { active: filter === 'cli' }]}
				role="tab"
				aria-selected={filter === 'cli'}
				onclick={() => (filter = 'cli')}
			>
				{appState.t.filterCli}
			</button>
		</div>

		<div class="tools-grid">
			{#each filteredTools as tool (tool.name)}
				<div class="tool-card">
					<div style="display:flex; justify-content:space-between; align-items:center; gap:6px;">
						<span class="tool-name">{tool.name}</span>
						<span class="pill {tool.tone} mono">{tool.badge}</span>
					</div>
					<p class="gate-text">{tool.desc[appState.lang]}</p>
				</div>
			{/each}
		</div>
	</div>
</div>
