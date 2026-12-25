<script lang="ts">
	import { QUICKSTART_STEPS } from '#lib/i18n.ts';
	import { appState } from '#lib/state.svelte.ts';
	import {
		BTN_SM,
		CONTAINER,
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
			<div class={SECTION_KICKER}>{appState.t.qsKicker}</div>
			<h2 class={SECTION_TITLE}>{appState.t.qsTitle}</h2>
			<p class={SECTION_DESC}>{appState.t.qsDesc}</p>
		</div>

		<div class="grid grid-cols-1 gap-4 min-[861px]:grid-cols-2 [&>*]:min-w-0">
			{#each QUICKSTART_STEPS as step (step.num)}
				<div
					class="flex min-w-0 flex-col gap-3 rounded-xl border border-slate-300 bg-white p-5 dark:border-zinc-700 dark:bg-obsidian-surface {step.fullWidth
						? 'min-[861px]:col-span-2'
						: ''}"
				>
					<div class="flex items-center gap-2.5">
						<span
							class="inline-flex h-7 w-7 shrink-0 items-center justify-center rounded-full border border-teal-500/40 bg-teal-500/14 font-mono text-xs font-bold text-teal-600 dark:text-teal-400"
						>
							{step.num}
						</span>
						<h3 class="m-0 text-base font-bold text-slate-900 dark:text-zinc-100">
							{step.title[appState.lang]}
						</h3>
					</div>

					<div
						class={step.commands.length > 1
							? 'grid grid-cols-1 gap-2.5 min-[861px]:grid-cols-2 [&>*]:min-w-0'
							: 'flex flex-col gap-2.5'}
					>
						{#each step.commands as item (item.cmd)}
							<div class="flex min-w-0 flex-col gap-1.5">
								{#if step.commands.length > 1}
									<div class="text-[11.5px] font-semibold text-slate-500 dark:text-zinc-500">
										{item.label[appState.lang]}
									</div>
								{/if}
								<div
									class="flex min-w-0 items-center justify-between gap-2.5 rounded-lg border border-slate-200 bg-slate-100 px-3 py-2 dark:border-zinc-800 dark:bg-obsidian-code"
								>
									<code
										class="min-w-0 flex-1 overflow-x-auto font-mono text-xs whitespace-nowrap text-teal-600 dark:text-teal-400"
									>
										{item.cmd}
									</code>
									<button
										type="button"
										class="{BTN_SM} shrink-0"
										aria-label="{appState.t.copyLabel}: {item.label[appState.lang]}"
										onclick={() => appState.copyText(item.cmd)}
									>
										{appState.t.copyLabel}
									</button>
								</div>
							</div>
						{/each}
					</div>

					<p class="m-0 text-[13.5px] leading-relaxed text-slate-600 dark:text-zinc-400">
						{step.note[appState.lang]}
					</p>
				</div>
			{/each}
		</div>
	</div>
</div>
