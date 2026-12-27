<script lang="ts">
	import { EXTERNAL_LINKS } from '#lib/constants.ts';
	import { appState } from '#lib/state.svelte.ts';
	import {
		BTN_KOFI,
		BTN_SPONSORS,
		BTN_TRAKTEER,
		CARD_SHADOW,
		CONTAINER,
		PILL_TEAL
	} from '#lib/ui/styles.ts';
</script>

<div class="py-11 sm:py-16">
	<div class={CONTAINER}>
		<div
			class="flex min-w-0 flex-wrap items-center justify-between gap-4.5 rounded-2xl border border-slate-300 bg-white px-4 py-5 sm:gap-7 sm:p-8 {CARD_SHADOW} dark:border-zinc-700 dark:bg-obsidian-surface"
		>
			<div class="min-w-0 max-w-[620px]">
				<span class="{PILL_TEAL} mb-2.5 text-left leading-[1.35] whitespace-normal">
					{appState.t.supKicker}
				</span>
				<h2 class="m-0 mb-2.5 text-2xl font-bold text-slate-900 dark:text-zinc-100">
					{appState.t.supTitle}
				</h2>
				<p class="m-0 text-[14.5px] leading-relaxed text-slate-600 dark:text-zinc-400">
					{appState.t.supDesc}
				</p>
			</div>
			<div class="flex w-full min-w-0 max-w-full flex-col gap-3 sm:w-auto sm:flex-row sm:flex-wrap">
				<a
					href={EXTERNAL_LINKS.githubSponsors}
					target="_blank"
					rel="noopener noreferrer"
					class="{BTN_SPONSORS} w-full justify-start text-left whitespace-normal sm:w-auto sm:justify-center"
				>
					<svg
						width="15"
						height="15"
						viewBox="0 0 24 24"
						fill="none"
						stroke="currentColor"
						stroke-width="2"
						stroke-linecap="round"
						stroke-linejoin="round"
						class="shrink-0"
						aria-hidden="true"
					>
						<path
							d="M19 14c1.49-1.46 3-3.21 3-5.5A5.5 5.5 0 0 0 16.5 3c-1.76 0-3 .5-4.5 2-1.5-1.5-2.74-2-4.5-2A5.5 5.5 0 0 0 2 8.5c0 2.3 1.5 4.05 3 5.5l7 7Z"
						/>
					</svg>
					<span>{appState.t.supGithubSponsors}</span>
				</a>
				<a
					href={EXTERNAL_LINKS.kofi}
					target="_blank"
					rel="noopener noreferrer"
					class="{BTN_KOFI} w-full justify-start text-left whitespace-normal sm:w-auto sm:justify-center"
				>
					<svg
						width="15"
						height="15"
						viewBox="0 0 24 24"
						fill="none"
						stroke="currentColor"
						stroke-width="2"
						stroke-linecap="round"
						stroke-linejoin="round"
						class="shrink-0"
						aria-hidden="true"
					>
						<path
							d="M10 2v2M14 2v2M16 8a1 1 0 0 1 1 1v8a4 4 0 0 1-4 4H7a4 4 0 0 1-4-4V9a1 1 0 0 1 1-1h14a4 4 0 1 1 0 8h-1"
						/>
					</svg>
					<span>{appState.t.supKofi}</span>
				</a>
				<a
					href={EXTERNAL_LINKS.trakteer}
					target="_blank"
					rel="noopener noreferrer"
					class="{BTN_TRAKTEER} w-full justify-start text-left whitespace-normal sm:w-auto sm:justify-center"
				>
					<svg
						width="15"
						height="15"
						viewBox="0 0 24 24"
						fill="none"
						stroke="currentColor"
						stroke-width="2"
						stroke-linecap="round"
						stroke-linejoin="round"
						class="shrink-0"
						aria-hidden="true"
					>
						<path
							d="M19 14c1.49-1.46 3-3.21 3-5.5A5.5 5.5 0 0 0 16.5 3c-1.76 0-3 .5-4.5 2-1.5-1.5-2.74-2-4.5-2A5.5 5.5 0 0 0 2 8.5c0 2.3 1.5 4.05 3 5.5l7 7Z"
						/>
					</svg>
					<span>{appState.t.supTrakteer}</span>
				</a>
			</div>
		</div>
	</div>
</div>
