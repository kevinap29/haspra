<script lang="ts">
	import { appState } from '#lib/state.svelte.ts';
	import {
		CONTAINER,
		PILL_AMBER,
		PILL_EMERALD,
		PILL_ROSE,
		PILL_SKY,
		PILL_TEAL,
		SECTION,
		SECTION_DESC,
		SECTION_HEAD,
		SECTION_KICKER,
		SECTION_TITLE
	} from '#lib/ui/styles.ts';

	const ARCH_NODE =
		'flex min-w-0 max-w-full flex-col gap-2.5 rounded-xl border border-slate-300 bg-white p-[18px] dark:border-zinc-700 dark:bg-obsidian-surface';
	const ROUTE_ROW =
		'flex min-w-0 flex-wrap items-center justify-between gap-x-2 gap-y-1.5 rounded-md bg-slate-100 px-2 py-[5px] text-xs dark:bg-obsidian-elevated';
</script>

<div class={SECTION}>
	<div class={CONTAINER}>
		<div class={SECTION_HEAD}>
			<div class={SECTION_KICKER}>{appState.t.archKicker}</div>
			<h2 class={SECTION_TITLE}>{appState.t.archTitle}</h2>
			<p class={SECTION_DESC}>{appState.t.archDesc}</p>
		</div>

		<div
			class="grid grid-cols-1 items-stretch gap-3.5 min-[961px]:grid-cols-[minmax(0,1fr)_auto_minmax(0,1.2fr)_auto_minmax(0,1fr)] [&>*]:min-w-0"
		>
			<div class={ARCH_NODE}>
				<span class="{PILL_SKY} self-start">{appState.t.nodeClientBadge}</span>
				<h3 class="m-0 text-base font-bold text-slate-900 dark:text-zinc-100">
					{appState.t.nodeClientTitle}
				</h3>
				<p class="m-0 text-[13px] text-slate-600 dark:text-zinc-400">
					{appState.t.nodeClientDesc}
				</p>
				<div
					class="mt-auto font-mono text-[11.5px] [overflow-wrap:anywhere] text-slate-500 dark:text-zinc-500"
				>
					https://haspra.example.com/mcp
				</div>
			</div>

			<div
				class="mx-auto my-0.5 flex flex-col items-center justify-center gap-1 px-1 text-[11px] font-semibold text-slate-500 min-[961px]:mx-0 min-[961px]:my-0 dark:text-zinc-500"
			>
				<span>HTTPS</span>
				<svg
					width="18"
					height="18"
					viewBox="0 0 24 24"
					fill="none"
					stroke="currentColor"
					stroke-width="2"
					stroke-linecap="round"
					stroke-linejoin="round"
					class="rotate-90 text-teal-600 min-[961px]:rotate-0 dark:text-teal-400"
					aria-hidden="true"
				>
					<path d="M5 12h14M13 5l7 7-7 7" />
				</svg>
				<span class="font-mono text-[10px]">Cloudflare / Caddy</span>
			</div>

			<div class="{ARCH_NODE} border-t-[3px] border-t-teal-500">
				<div class="flex flex-wrap items-center justify-between gap-1.5">
					<span class="{PILL_TEAL} font-mono">:5100</span>
					<span class={PILL_EMERALD}>{appState.t.nodePubBadge}</span>
				</div>
				<h3 class="m-0 text-base font-bold text-slate-900 dark:text-zinc-100">
					{appState.t.nodePubTitle}
				</h3>
				<ul class="m-0 flex list-none flex-col gap-1.5 p-0 font-mono">
					<li class={ROUTE_ROW}>
						<span class="min-w-0 [overflow-wrap:anywhere]">/mcp</span>
						<span class={PILL_EMERALD}>200</span>
					</li>
					<li class={ROUTE_ROW}>
						<span class="min-w-0 [overflow-wrap:anywhere]">/oauth/* &amp; /.well-known/*</span>
						<span class={PILL_EMERALD}>200</span>
					</li>
					<li class={ROUTE_ROW}>
						<span class="min-w-0 [overflow-wrap:anywhere]">/healthz</span>
						<span class={PILL_EMERALD}>200</span>
					</li>
					<li class={ROUTE_ROW}>
						<span class="min-w-0 [overflow-wrap:anywhere]">/admin/*</span>
						<span class={PILL_ROSE}>404</span>
					</li>
				</ul>
			</div>

			<div
				class="flex flex-col items-center justify-center gap-1.5 rounded-lg border border-dashed border-rose-400 bg-rose-600/6 px-3 py-2 text-center text-[11px] font-bold text-rose-600 dark:text-rose-400"
			>
				<svg
					width="18"
					height="18"
					viewBox="0 0 24 24"
					fill="none"
					stroke="currentColor"
					stroke-width="2"
					stroke-linecap="round"
					stroke-linejoin="round"
					aria-hidden="true"
				>
					<circle cx="12" cy="12" r="10" />
					<path d="m4.9 4.9 14.2 14.2" />
				</svg>
				<span>{appState.t.archWallLabel}</span>
			</div>

			<div class="{ARCH_NODE} border-t-[3px] border-t-amber-500">
				<div class="flex flex-wrap items-center justify-between gap-1.5">
					<span class="{PILL_AMBER} font-mono">127.0.0.1:5101</span>
					<span class={PILL_AMBER}>{appState.t.nodeAdminBadge}</span>
				</div>
				<h3 class="m-0 text-base font-bold text-slate-900 dark:text-zinc-100">
					{appState.t.nodeAdminTitle}
				</h3>
				<ul class="m-0 flex list-none flex-col gap-1.5 p-0 font-mono">
					<li class={ROUTE_ROW}>
						<span class="min-w-0 [overflow-wrap:anywhere]">Host allowlist</span>
						<span class={PILL_TEAL}>Strict</span>
					</li>
					<li class={ROUTE_ROW}>
						<span class="min-w-0 [overflow-wrap:anywhere]">Zero CORS + Sec-Fetch-Site</span>
						<span class={PILL_TEAL}>Active</span>
					</li>
					<li class={ROUTE_ROW}>
						<span class="min-w-0 [overflow-wrap:anywhere]">X-Haspra-Csrf + CSP nonce</span>
						<span class={PILL_TEAL}>Per-boot</span>
					</li>
					<li class={ROUTE_ROW}>
						<span class="min-w-0 [overflow-wrap:anywhere]">SSE Live Audit &amp; Approvals</span>
						<span class={PILL_EMERALD}>Local</span>
					</li>
				</ul>
			</div>
		</div>
	</div>
</div>
