<script lang="ts">
	import SeoHead from '#lib/components/SeoHead.svelte';
	import { demoAssetHref } from '#lib/paths.ts';
	import { buildWebApplicationJsonLd } from '#lib/seo.ts';
	import { appState } from '#lib/state.svelte.ts';
	import { BTN_PRIMARY, CARD_SHADOW, CONTAINER, PILL_EMERALD, PILL_TEAL } from '#lib/ui/styles.ts';

	const demoJsonLd = buildWebApplicationJsonLd();
	let demoHtmlUrl = $derived(demoAssetHref());
</script>

<SeoHead
	title={appState.t.pageTitleDemo}
	description={appState.t.demoDesc}
	canonicalPath="/demo/"
	lang={appState.lang}
	type="website"
	jsonLd={demoJsonLd}
/>

<section class="pt-4.5 pb-10 sm:pt-7 sm:pb-14">
	<div class={CONTAINER}>
		<div
			class="mb-4.5 flex min-w-0 flex-wrap items-center justify-between gap-3 rounded-xl border border-slate-300 bg-white px-4 py-3.5 sm:gap-4 sm:px-5 sm:py-4 dark:border-zinc-700 dark:bg-obsidian-surface"
		>
			<div class="min-w-0 flex-[1_1_260px]">
				<div class="mb-1 flex flex-wrap items-center gap-2">
					<span class={PILL_TEAL}>{appState.t.demoBadge}</span>
					<span class="font-mono text-xs text-slate-500 dark:text-zinc-500">demo.html</span>
				</div>
				<h1 class="m-0 mb-1 text-xl font-bold text-slate-900 dark:text-zinc-100">
					{appState.t.demoTitle}
				</h1>
				<p class="m-0 text-[13.5px] text-slate-600 dark:text-zinc-400">
					{appState.t.demoDesc}
				</p>
			</div>
			<a
				href={demoHtmlUrl}
				target="_blank"
				rel="noopener noreferrer"
				class="{BTN_PRIMARY} w-full text-center whitespace-normal sm:w-auto sm:whitespace-nowrap"
			>
				{appState.t.demoFullscreen}
			</a>
		</div>

		<div
			class="min-w-0 max-w-full overflow-hidden rounded-2xl border border-slate-300 bg-white {CARD_SHADOW} dark:border-zinc-700 dark:bg-obsidian-surface"
		>
			<div
				class="flex min-w-0 items-center justify-between gap-2 border-b border-slate-200 bg-slate-100 px-3 py-2.5 sm:gap-3 sm:px-4 dark:border-zinc-800 dark:bg-obsidian-elevated"
			>
				<div class="flex shrink-0 items-center gap-1.5">
					<span class="h-2.5 w-2.5 rounded-full bg-rose-400"></span>
					<span class="h-2.5 w-2.5 rounded-full bg-amber-400"></span>
					<span class="h-2.5 w-2.5 rounded-full bg-emerald-400"></span>
				</div>
				<div
					class="min-w-0 max-w-[420px] flex-1 truncate rounded-md border border-slate-200 bg-white px-2.5 py-1 text-center font-mono text-[11.5px] text-slate-600 dark:border-zinc-800 dark:bg-obsidian-surface dark:text-zinc-400"
				>
					http://127.0.0.1:5101/ &mdash; Localhost-Only Console
				</div>
				<span class="{PILL_EMERALD} shrink-0 font-mono">MOCK MODE</span>
			</div>
			<iframe
				class="block h-[70vh] min-h-[520px] w-full border-0 bg-obsidian-canvas sm:h-[calc(100vh-155px)] sm:min-h-[760px]"
				src={demoHtmlUrl}
				title="Haspra Admin Dashboard Interactive Simulator"
			></iframe>
			<div
				class="flex flex-wrap items-center justify-between gap-2.5 border-t border-slate-200 bg-slate-100 px-3 py-2.5 text-xs text-slate-500 sm:px-4 dark:border-zinc-800 dark:bg-obsidian-elevated dark:text-zinc-500"
			>
				<span>{appState.t.demoFallback}</span>
				<a
					href={demoHtmlUrl}
					target="_blank"
					rel="noopener noreferrer"
					class="font-mono text-teal-600 hover:underline dark:text-teal-400"
				>
					demo.html &#8599;
				</a>
			</div>
		</div>
	</div>
</section>
