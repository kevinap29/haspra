<script lang="ts">
	import { page } from '$app/state';
	import { APP_VERSION, DEFAULT_DOC_SLUG, EXTERNAL_LINKS } from '#lib/constants.ts';
	import { I18N, type Lang } from '#lib/i18n.ts';
	import { changelogHref, demoHref, docHref } from '#lib/paths.ts';
	import { appState } from '#lib/state.svelte.ts';
	import { CONTAINER, PILL_TEAL } from '#lib/ui/styles.ts';
	import BrandLogo from './BrandLogo.svelte';

	let activeLang = $derived<Lang>(
		page.params.lang === 'en' || page.params.lang === 'id' ? page.params.lang : appState.lang
	);
	let t = $derived(I18N[activeLang]);

	const FOOTER_LINK =
		'text-[12.5px] text-slate-600 transition-colors hover:text-teal-600 dark:text-zinc-400 dark:hover:text-teal-400';
	const GROUP_DIVIDER = 'hidden h-3.5 w-px bg-slate-200 sm:block dark:bg-zinc-800';
</script>

<footer
	class="mt-auto border-t border-slate-200 bg-white py-7 dark:border-zinc-800 dark:bg-obsidian-surface"
>
	<div class="{CONTAINER} flex flex-col gap-4 lg:flex-row lg:items-center lg:justify-between">
		<div class="flex items-center gap-2.5">
			<BrandLogo />
			<div>
				<div class="flex items-center gap-1.5 text-sm font-bold text-slate-900 dark:text-zinc-100">
					<span>Haspra</span>
					<a
						href={changelogHref()}
						class="{PILL_TEAL} px-[7px] py-px font-mono text-[10.5px] tabular-nums transition-colors hover:border-teal-400 hover:bg-teal-500/20"
						aria-label={`Haspra Changelog ${APP_VERSION}`}
					>
						{APP_VERSION}
					</a>
				</div>
				<div class="text-xs text-slate-500 dark:text-zinc-500">{t.footerTagline}</div>
			</div>
		</div>

		<div class="flex flex-wrap items-center gap-x-4 gap-y-2.5">
			<div class="flex flex-wrap items-center gap-x-3.5 gap-y-1.5">
				<a
					href={docHref('en', DEFAULT_DOC_SLUG)}
					class={FOOTER_LINK}
					onclick={() => appState.setLang('en')}
				>
					Docs (EN)
				</a>
				<a
					href={docHref('id', DEFAULT_DOC_SLUG)}
					class={FOOTER_LINK}
					onclick={() => appState.setLang('id')}
				>
					Docs (ID)
				</a>
				<a href={changelogHref()} class={FOOTER_LINK}>{t.navChangelog}</a>
				<a href={demoHref()} class={FOOTER_LINK}>{t.navDemo}</a>
			</div>

			<span class={GROUP_DIVIDER} aria-hidden="true"></span>

			<div class="flex flex-wrap items-center gap-x-3.5 gap-y-1.5">
				<a
					href={EXTERNAL_LINKS.github}
					target="_blank"
					rel="noopener noreferrer"
					class={FOOTER_LINK}
				>
					GitHub &#8599;
				</a>
				<button
					type="button"
					class="{FOOTER_LINK} cursor-pointer border-0 bg-transparent p-0"
					onclick={() => (appState.supportOpen = true)}
				>
					{t.supportBtn}
				</button>
			</div>

			<span class={GROUP_DIVIDER} aria-hidden="true"></span>

			<div class="flex flex-wrap items-center gap-x-3.5 gap-y-1.5">
				<a
					href={EXTERNAL_LINKS.vaultra}
					target="_blank"
					rel="noopener noreferrer"
					class={FOOTER_LINK}
				>
					Vaultra MCP &#8599;
				</a>
				<a
					href={EXTERNAL_LINKS.muara}
					target="_blank"
					rel="noopener noreferrer"
					class={FOOTER_LINK}
				>
					Muara &#8599;
				</a>
				<a
					href={EXTERNAL_LINKS.mainapidev}
					target="_blank"
					rel="noopener noreferrer"
					class={FOOTER_LINK}
				>
					mainapidev.web.id
				</a>
				<a
					href={EXTERNAL_LINKS.portfolio}
					target="_blank"
					rel="noopener noreferrer"
					class={FOOTER_LINK}
				>
					kevinap29.github.io
				</a>
			</div>
		</div>
	</div>
</footer>
