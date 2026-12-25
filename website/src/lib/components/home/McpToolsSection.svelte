<script lang="ts">
	import { TOOLS_DATA, type ToolCategory } from '#lib/i18n.ts';
	import { appState } from '#lib/state.svelte.ts';
	import {
		CONTAINER,
		pillToneClass,
		SECTION,
		SECTION_DESC,
		SECTION_HEAD,
		SECTION_KICKER,
		SECTION_TITLE
	} from '#lib/ui/styles.ts';

	let filter = $state<ToolCategory>('all');

	let filteredTools = $derived(
		filter === 'all' ? TOOLS_DATA : TOOLS_DATA.filter((item) => item.cat === filter)
	);

	const FILTER_BTN_BASE =
		'cursor-pointer rounded-full border px-3.5 py-1.5 text-xs font-semibold transition-colors';
	const FILTER_BTN_ACTIVE = 'border-teal-500 bg-teal-600 text-white';
	const FILTER_BTN_IDLE =
		'border-slate-300 bg-white text-slate-600 hover:bg-slate-200 hover:text-slate-900 dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-400 dark:hover:bg-obsidian-hover dark:hover:text-zinc-100';
</script>

<div class={SECTION}>
	<div class={CONTAINER}>
		<div class={SECTION_HEAD}>
			<div class={SECTION_KICKER}>{appState.t.toolsKicker}</div>
			<h2 class={SECTION_TITLE}>{appState.t.toolsTitle}</h2>
			<p class={SECTION_DESC}>{appState.t.toolsDesc}</p>
		</div>

		<div class="mb-5 flex flex-wrap gap-2" role="tablist" aria-label="Filter MCP Tools">
			<button
				type="button"
				class="{FILTER_BTN_BASE} {filter === 'all' ? FILTER_BTN_ACTIVE : FILTER_BTN_IDLE}"
				role="tab"
				aria-selected={filter === 'all'}
				onclick={() => (filter = 'all')}
			>
				{appState.t.filterAll}
			</button>
			<button
				type="button"
				class="{FILTER_BTN_BASE} {filter === 'read' ? FILTER_BTN_ACTIVE : FILTER_BTN_IDLE}"
				role="tab"
				aria-selected={filter === 'read'}
				onclick={() => (filter = 'read')}
			>
				{appState.t.filterRead}
			</button>
			<button
				type="button"
				class="{FILTER_BTN_BASE} {filter === 'write' ? FILTER_BTN_ACTIVE : FILTER_BTN_IDLE}"
				role="tab"
				aria-selected={filter === 'write'}
				onclick={() => (filter = 'write')}
			>
				{appState.t.filterWrite}
			</button>
			<button
				type="button"
				class="{FILTER_BTN_BASE} {filter === 'cli' ? FILTER_BTN_ACTIVE : FILTER_BTN_IDLE}"
				role="tab"
				aria-selected={filter === 'cli'}
				onclick={() => (filter = 'cli')}
			>
				{appState.t.filterCli}
			</button>
		</div>

		<div class="grid grid-cols-1 gap-3.5 sm:grid-cols-2 lg:grid-cols-4 [&>*]:min-w-0">
			{#each filteredTools as tool (tool.name)}
				<div
					class="flex min-w-0 flex-col gap-2.5 rounded-xl border border-slate-300 bg-white p-[18px] transition-colors hover:border-teal-500/60 dark:border-zinc-700 dark:bg-obsidian-surface"
				>
					<div class="flex flex-wrap items-center justify-between gap-2">
						<span class="font-mono text-[13.5px] font-bold text-slate-900 dark:text-zinc-100">
							{tool.name}
						</span>
						<span class="{pillToneClass(tool.tone)} font-mono">{tool.badge}</span>
					</div>
					<p class="m-0 text-[13.5px] leading-relaxed text-slate-600 dark:text-zinc-400">
						{tool.desc[appState.lang]}
					</p>
				</div>
			{/each}
		</div>
	</div>
</div>
