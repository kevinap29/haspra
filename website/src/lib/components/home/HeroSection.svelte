<script lang="ts">
	import { DEFAULT_DOC_SLUG, INSTALL_CMDS } from '#lib/constants.ts';
	import { demoHref, docHref } from '#lib/paths.ts';
	import { appState } from '#lib/state.svelte.ts';
	import {
		BTN_DEFAULT,
		BTN_PRIMARY,
		BTN_SM,
		BTN_SM_PRIMARY,
		CARD_SHADOW,
		CONTAINER,
		HERO_GLOW,
		PILL_AMBER,
		PILL_EMERALD,
		PILL_ROSE,
		PILL_TEAL
	} from '#lib/ui/styles.ts';

	type OsTab = 'win' | 'unix';
	type PreviewStatus = 'pending' | 'allowed' | 'rejected';

	let osTab = $state<OsTab>('win');
	let previewStatus = $state<PreviewStatus>('pending');

	let activeCmd = $derived(INSTALL_CMDS[osTab]);

	let statusPillClass = $derived(
		previewStatus === 'allowed'
			? `${PILL_EMERALD} tabular-nums`
			: previewStatus === 'rejected'
				? `${PILL_ROSE} tabular-nums`
				: `${PILL_AMBER} tabular-nums`
	);

	let statusLabel = $derived(
		previewStatus === 'allowed'
			? appState.t.statusAllowed
			: previewStatus === 'rejected'
				? appState.t.statusRejected
				: appState.t.statusPending
	);

	const INSTALL_TAB_BASE =
		'cursor-pointer rounded-md border-0 px-2.5 py-1 text-xs font-semibold transition-colors';
	const INSTALL_TAB_ACTIVE =
		'bg-white text-slate-900 shadow-xs dark:bg-obsidian-surface dark:text-zinc-100';
	const INSTALL_TAB_IDLE =
		'bg-transparent text-slate-500 hover:text-slate-900 dark:text-zinc-400 dark:hover:text-zinc-100';
</script>

<div class="{HERO_GLOW} py-7 sm:py-10 min-[981px]:pt-16 min-[981px]:pb-[72px]">
	<div
		class="{CONTAINER} grid grid-cols-1 items-center gap-8 min-[981px]:grid-cols-[minmax(0,1.08fr)_minmax(0,0.92fr)] min-[981px]:gap-11 [&>*]:min-w-0"
	>
		<div class="min-w-0">
			<span class="{PILL_TEAL} text-left leading-[1.35] whitespace-normal">
				{appState.t.heroEyebrow}
			</span>
			<h1
				class="my-3.5 text-[clamp(28px,7.5vw,48px)] leading-[1.12] font-extrabold tracking-[-0.03em] break-words text-slate-900 dark:text-zinc-100"
			>
				{appState.t.heroTitlePre}<span class="text-teal-600 dark:text-teal-400"
					>{appState.t.heroTitleAccent}</span
				>
			</h1>
			<p class="m-0 mb-6 max-w-[560px] text-base leading-relaxed text-slate-600 dark:text-zinc-400">
				{appState.t.heroSub}
			</p>

			<!-- OS Install Switcher -->
			<div
				class="mb-[22px] min-w-0 overflow-hidden rounded-xl border border-slate-300 bg-white {CARD_SHADOW} dark:border-zinc-700 dark:bg-obsidian-surface"
			>
				<div
					class="flex flex-wrap items-center justify-between gap-2 border-b border-slate-200 bg-slate-100 px-3 py-2 dark:border-zinc-800 dark:bg-obsidian-elevated"
				>
					<div
						class="inline-flex flex-wrap items-center gap-1"
						role="tablist"
						aria-label="Operating System Install Command"
					>
						<button
							type="button"
							class="{INSTALL_TAB_BASE} {osTab === 'win' ? INSTALL_TAB_ACTIVE : INSTALL_TAB_IDLE}"
							role="tab"
							aria-selected={osTab === 'win'}
							onclick={() => (osTab = 'win')}
						>
							Windows (PowerShell)
						</button>
						<button
							type="button"
							class="{INSTALL_TAB_BASE} {osTab === 'unix' ? INSTALL_TAB_ACTIVE : INSTALL_TAB_IDLE}"
							role="tab"
							aria-selected={osTab === 'unix'}
							onclick={() => (osTab = 'unix')}
						>
							Linux / macOS
						</button>
					</div>
					<span class={PILL_EMERALD}>{appState.t.shaPill}</span>
				</div>
				<div
					class="flex items-center justify-between gap-2.5 bg-slate-100 px-3.5 py-3 dark:bg-obsidian-code"
				>
					<code
						class="min-w-0 flex-1 overflow-x-auto font-mono text-[12.5px] whitespace-nowrap text-teal-600 dark:text-teal-400"
					>
						{activeCmd}
					</code>
					<button
						type="button"
						class="{BTN_SM} shrink-0"
						aria-label="Copy install command"
						onclick={() => appState.copyText(activeCmd)}
					>
						{appState.t.copyLabel}
					</button>
				</div>
			</div>

			<div class="flex flex-wrap items-center gap-3">
				<a href={demoHref()} class={BTN_PRIMARY}>{appState.t.heroDemoCta}</a>
				<a href={docHref(appState.lang, DEFAULT_DOC_SLUG)} class={BTN_DEFAULT}>
					{appState.t.heroDocsCta}
				</a>
			</div>
		</div>

		<!-- Interactive Mini Security Console Preview Card -->
		<div
			class="min-w-0 overflow-hidden rounded-2xl border border-slate-300 bg-white {CARD_SHADOW} dark:border-zinc-700 dark:bg-obsidian-surface"
			aria-label="Interactive Gate 4 Approval Preview"
		>
			<div
				class="flex flex-wrap items-center justify-between gap-2 border-b border-slate-200 bg-slate-100 px-3.5 py-2.5 dark:border-zinc-800 dark:bg-obsidian-elevated"
			>
				<div class="flex min-w-0 items-center gap-1.5">
					<span class="h-2.5 w-2.5 shrink-0 rounded-full bg-rose-400"></span>
					<span class="h-2.5 w-2.5 shrink-0 rounded-full bg-amber-400"></span>
					<span class="h-2.5 w-2.5 shrink-0 rounded-full bg-emerald-400"></span>
					<span class="ml-1.5 truncate font-mono text-xs text-slate-600 dark:text-zinc-400">
						127.0.0.1:5101 &mdash; Gate 4
					</span>
				</div>
				<span class={statusPillClass}>{statusLabel}</span>
			</div>

			<div class="flex flex-col gap-3 p-3.5 sm:p-4">
				<div class="flex flex-wrap items-start justify-between gap-2">
					<div class="min-w-0 [overflow-wrap:anywhere]">
						<div class="font-mono text-[13px] font-bold text-slate-900 dark:text-zinc-100">
							apply_edits
						</div>
						<div class="font-mono text-[11.5px] text-slate-500 dark:text-zinc-500">
							my-app &middot; src/Auth/TokenPolicy.cs
						</div>
					</div>
					<span class="{PILL_TEAL} shrink-0 font-mono">SHA-256 pre-check</span>
				</div>

				<div
					class="overflow-x-auto rounded-lg border border-slate-200 bg-slate-100 py-2 font-mono text-[11.5px] leading-[1.6] dark:border-zinc-800 dark:bg-obsidian-code"
					aria-label="Unified Diff Preview"
				>
					<div class="px-3 whitespace-pre text-slate-500 dark:text-zinc-500">
						@@ -18,4 +18,5 @@ public sealed class TokenPolicy
					</div>
					<div class="px-3 whitespace-pre text-slate-500 dark:text-zinc-500">
						{'   public static TimeSpan AccessTtl => TimeSpan.FromMinutes(15);'}
					</div>
					<div
						class="bg-rose-600/10 px-3 whitespace-pre text-rose-700 dark:bg-rose-600/12 dark:text-rose-400"
					>
						{'-  public static bool RequirePkce => false;'}
					</div>
					<div
						class="bg-emerald-500/12 px-3 whitespace-pre text-emerald-700 dark:text-emerald-400"
					>
						{'+  public static bool RequirePkce => true;'}
					</div>
					<div
						class="bg-emerald-500/12 px-3 whitespace-pre text-emerald-700 dark:text-emerald-400"
					>
						{'+  public static bool EnforceLoopbackHost => true;'}
					</div>
				</div>

				<div class="flex flex-wrap items-center justify-between gap-2 pt-0.5">
					<div class="flex flex-wrap gap-2">
						<button
							type="button"
							class={BTN_SM_PRIMARY}
							disabled={previewStatus !== 'pending'}
							onclick={() => (previewStatus = 'allowed')}
						>
							{appState.t.approveOnce}
						</button>
						<button
							type="button"
							class={BTN_SM}
							disabled={previewStatus !== 'pending'}
							onclick={() => (previewStatus = 'rejected')}
						>
							{appState.t.rejectBtn}
						</button>
					</div>
					<button
						type="button"
						class="cursor-pointer border-0 bg-transparent p-0 font-mono text-[11.5px] text-slate-500 transition-colors hover:text-teal-600 dark:text-zinc-400 dark:hover:text-teal-400"
						onclick={() => (previewStatus = 'pending')}
					>
						{appState.t.resetPreview}
					</button>
				</div>
			</div>
		</div>
	</div>
</div>
