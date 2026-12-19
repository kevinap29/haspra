<script lang="ts">
	import { base } from '$app/paths';
	import { page } from '$app/state';
	import { APP_VERSION, DEFAULT_DOC_SLUG, EXTERNAL_LINKS } from '$lib/constants';
	import { I18N, type Lang } from '$lib/i18n';
	import { appState } from '$lib/state.svelte';
	import BrandLogo from './BrandLogo.svelte';

	let activeLang = $derived<Lang>(
		page.params.lang === 'en' || page.params.lang === 'id' ? page.params.lang : appState.lang
	);
	let t = $derived(I18N[activeLang]);
</script>

<footer class="footer">
	<div class="container footer-inner">
		<div style="display:flex; align-items:center; gap:10px;">
			<BrandLogo />
			<div>
				<div style="font-weight:700; font-size:14px; display:flex; align-items:center; gap:6px;">
					<span>Haspra</span>
					<a
						href="{base}/changelog/"
						class="pill pill-teal mono footer-version-pill"
						aria-label={`Haspra Changelog ${APP_VERSION}`}
					>
						{APP_VERSION}
					</a>
				</div>
				<div style="font-size:12px; color:var(--text-muted);">{t.footerTagline}</div>
			</div>
		</div>

		<div class="footer-links">
			<a
				href="{base}/en/docs/{DEFAULT_DOC_SLUG}/"
				onclick={() => appState.setLang('en')}
			>
				Docs (EN)
			</a>
			<a
				href="{base}/id/docs/{DEFAULT_DOC_SLUG}/"
				onclick={() => appState.setLang('id')}
			>
				Docs (ID)
			</a>
			<a href="{base}/changelog/">{t.navChangelog}</a>
			<a href="{base}/demo/">{t.navDemo}</a>
			<a href={EXTERNAL_LINKS.github} target="_blank" rel="noopener noreferrer">GitHub ↗</a>
			<button
				type="button"
				class="footer-btn-link"
				onclick={() => (appState.supportOpen = true)}
			>
				{t.supportBtn}
			</button>
			<a href={EXTERNAL_LINKS.kofi} target="_blank" rel="noopener noreferrer">Ko-fi</a>
			<a href={EXTERNAL_LINKS.trakteer} target="_blank" rel="noopener noreferrer">Trakteer</a>
			<a href={EXTERNAL_LINKS.mainapidev} target="_blank" rel="noopener noreferrer">
				mainapidev.web.id
			</a>
			<a href={EXTERNAL_LINKS.portfolio} target="_blank" rel="noopener noreferrer">
				kevinap29.github.io
			</a>
		</div>
	</div>
</footer>
