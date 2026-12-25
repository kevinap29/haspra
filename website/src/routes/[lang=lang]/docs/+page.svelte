<script lang="ts">
	import DocsShell from '#lib/components/DocsShell.svelte';
	import SeoHead from '#lib/components/SeoHead.svelte';
	import { DEFAULT_DOC_SLUG } from '#lib/constants.ts';
	import { buildDocTechArticleJsonLd, getDocAlternates } from '#lib/seo.ts';
	import type { PageData } from './$types';

	interface Props {
		data: PageData;
	}

	let { data }: Props = $props();

	let canonicalPath = $derived(`/${data.doc.lang}/docs/${DEFAULT_DOC_SLUG}/`);
	const alternates = getDocAlternates(DEFAULT_DOC_SLUG);
	let jsonLd = $derived(buildDocTechArticleJsonLd(data.doc, canonicalPath));
</script>

<SeoHead
	title={`${data.doc.meta.title} — Haspra Docs`}
	description={data.doc.meta.lead}
	{canonicalPath}
	lang={data.doc.lang}
	type="article"
	{alternates}
	{jsonLd}
/>

<DocsShell doc={data.doc} />
