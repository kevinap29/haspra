<script lang="ts">
	import { browser } from '$app/environment';
	import { goto } from '$app/navigation';
	import { base } from '$app/paths';
	import SeoHead from '$lib/components/SeoHead.svelte';
	import { DEFAULT_DOC_SLUG } from '$lib/constants';
	import { appState } from '$lib/state.svelte';
	import { BTN_DEFAULT, BTN_PRIMARY, SECTION_DESC, SECTION_TITLE } from '$lib/ui/styles';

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

<section class="py-14 sm:py-20">
	<div class="mx-auto w-full max-w-[520px] px-4 text-center sm:px-6">
		<h1 class={SECTION_TITLE}>{appState.t.navDocs}</h1>
		<p class="{SECTION_DESC} mb-5">Redirecting to Haspra Documentation...</p>
		<div class="flex flex-wrap justify-center gap-3">
			<a href="{base}/en/docs/{DEFAULT_DOC_SLUG}/" class={BTN_PRIMARY}>Documentation (EN)</a>
			<a href="{base}/id/docs/{DEFAULT_DOC_SLUG}/" class={BTN_DEFAULT}>Dokumentasi (ID)</a>
		</div>
	</div>
</section>
