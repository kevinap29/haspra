<script lang="ts">
	import { GATES_DATA } from '#lib/i18n.ts';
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
</script>

<div class={SECTION}>
	<div class={CONTAINER}>
		<div class={SECTION_HEAD}>
			<div class={SECTION_KICKER}>{appState.t.gatesKicker}</div>
			<h2 class={SECTION_TITLE}>{appState.t.gatesTitle}</h2>
			<p class={SECTION_DESC}>{appState.t.gatesDesc}</p>
		</div>

		<div class="grid grid-cols-1 gap-4 md:grid-cols-6 [&>*]:min-w-0">
			{#each GATES_DATA as gate (gate.badge)}
				<div
					class="flex min-w-0 flex-col gap-2.5 rounded-xl border border-slate-300 bg-white p-5 transition-[border-color,transform] duration-150 hover:-translate-y-0.5 hover:border-teal-500/60 dark:border-zinc-700 dark:bg-obsidian-surface {gate.span ===
					'gate-span-3'
						? 'md:col-span-3'
						: 'md:col-span-2'}"
				>
					<span class="{pillToneClass(gate.tone)} self-start font-mono">{gate.badge}</span>
					<h3 class="m-0 text-base font-bold text-slate-900 dark:text-zinc-100">
						{gate.title[appState.lang]}
					</h3>
					<p class="m-0 text-[13.5px] leading-relaxed text-slate-600 dark:text-zinc-400">
						{gate.text[appState.lang]}
					</p>
				</div>
			{/each}
		</div>
	</div>
</div>
