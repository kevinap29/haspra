<script lang="ts">
	import { browser } from '$app/env';
	import { goto } from '$app/navigation';
	import SeoHead from '#lib/components/SeoHead.svelte';
	import { DEFAULT_DOC_SLUG } from '#lib/constants.ts';
	import { docHref } from '#lib/paths.ts';
	import { appState } from '#lib/state.svelte.ts';
	import { BTN_DEFAULT, BTN_PRIMARY, SECTION_DESC, SECTION_TITLE } from '#lib/ui/styles.ts';

	let targetUrl = $derived(docHref(appState.lang, DEFAULT_DOC_SLUG));
	let enDocsHref = $derived(docHref('en', DEFAULT_DOC_SLUG));
	let idDocsHref = $derived(docHref('id', DEFAULT_DOC_SLUG));

	$effect(() => {
		if (!browser) return;
		void goto(targetUrl, { replace: true });
	});
</script>

<SeoHead
	title="Haspra Documentation"
	description="Redirecting to Haspra Documentation — Self-contained .NET 10 local workspace MCP daemon."
	canonicalPath={`/en/docs/${DEFAULT_DOC_SLUG}/`}
	noindex={true}
/>

<svelte:head>
	<meta http-equiv="refresh" content="0;url={enDocsHref}" />
</svelte:head>

<section class="py-14 sm:py-20">
	<div class="mx-auto w-full max-w-[520px] px-4 text-center sm:px-6">
		<h1 class={SECTION_TITLE}>{appState.t.navDocs}</h1>
		<p class="{SECTION_DESC} mb-5">Redirecting to Haspra Documentation...</p>
		<div class="flex flex-wrap justify-center gap-3">
			<a href={enDocsHref} class={BTN_PRIMARY}>Documentation (EN)</a>
			<a href={idDocsHref} class={BTN_DEFAULT}>Dokumentasi (ID)</a>
		</div>
	</div>
</section>
