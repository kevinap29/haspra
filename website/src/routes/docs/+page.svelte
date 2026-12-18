<script lang="ts">
	import { browser } from '$app/environment';
	import { goto } from '$app/navigation';
	import { base } from '$app/paths';
	import SeoHead from '$lib/components/SeoHead.svelte';
	import { DEFAULT_DOC_SLUG } from '$lib/constants';
	import { appState } from '$lib/state.svelte';

	let targetUrl = $derived(`${base}/${appState.lang}/docs/${DEFAULT_DOC_SLUG}/`);

	$effect(() => {
		if (!browser) return;
		void goto(targetUrl, { replaceState: true });
	});
</script>

<SeoHead
	title="Haspra Documentation"
	description="Redirecting to Haspra Documentation — Self-contained .NET 10 local workspace MCP daemon."
	canonicalPath={`/en/docs/${DEFAULT_DOC_SLUG}/`}
	noindex={true}
/>

<svelte:head>
	<meta http-equiv="refresh" content="0;url={base}/en/docs/{DEFAULT_DOC_SLUG}/" />
</svelte:head>

<section class="section" style="border-bottom:none;">
	<div class="container" style="text-align:center; max-width:520px;">
		<h1 class="section-title">{appState.t.navDocs}</h1>
		<p class="section-desc" style="margin-bottom:20px;">
			Redirecting to Haspra Documentation...
		</p>
		<div style="display:flex; gap:12px; justify-content:center; flex-wrap:wrap;">
			<a href="{base}/en/docs/{DEFAULT_DOC_SLUG}/" class="btn btn-primary">
				Documentation (EN)
			</a>
			<a href="{base}/id/docs/{DEFAULT_DOC_SLUG}/" class="btn">
				Dokumentasi (ID)
			</a>
		</div>
	</div>
</section>
