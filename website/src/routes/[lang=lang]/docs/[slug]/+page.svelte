<script lang="ts">
	import DocsShell from '#lib/components/DocsShell.svelte';
	import SeoHead from '#lib/components/SeoHead.svelte';
	import {
		buildDocBreadcrumbJsonLd,
		buildDocTechArticleJsonLd,
		getDocAlternates
	} from '#lib/seo.ts';
	import type { PageData } from './$types';

	interface Props {
		data: PageData;
	}

	let { data }: Props = $props();

	let slug = $derived(data.doc.meta.slug);
	let canonicalPath = $derived(`/${data.doc.lang}/docs/${slug}/`);
	let alternates = $derived(getDocAlternates(slug));
	let jsonLd = $derived([
		buildDocTechArticleJsonLd(data.doc, canonicalPath),
		buildDocBreadcrumbJsonLd(data.doc.lang, data.doc.meta.title, canonicalPath)
	]);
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
