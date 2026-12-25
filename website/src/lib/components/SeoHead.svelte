<script lang="ts">
	import { OG_IMAGE_URL, SITE_NAME } from '#lib/constants.ts';
	import type { Lang } from '#lib/i18n.ts';
	import { toAbsoluteSiteUrl, type SeoAlternates } from '#lib/seo.ts';

	interface Props {
		title: string;
		description: string;
		canonicalPath: string;
		lang?: Lang;
		type?: 'website' | 'article';
		alternates?: SeoAlternates;
		noindex?: boolean;
		jsonLd?: Record<string, unknown> | Record<string, unknown>[];
	}

	let {
		title,
		description,
		canonicalPath,
		lang = 'en',
		type = 'website',
		alternates,
		noindex = false,
		jsonLd
	}: Props = $props();

	let canonicalUrl = $derived(toAbsoluteSiteUrl(canonicalPath));
	let robotsContent = $derived(
		noindex ? 'noindex, nofollow' : 'index, follow, max-image-preview:large'
	);
	let ogLocale = $derived(lang === 'id' ? 'id_ID' : 'en_US');
	let ogLocaleAlternate = $derived(lang === 'id' ? 'en_US' : 'id_ID');
	let ogImageAlt = $derived(
		lang === 'id'
			? 'Haspra — Daemon MCP Workspace Lokal .NET 10 dengan 5 Gerbang Keamanan dan Approval Diff Lokal'
			: 'Haspra — .NET 10 Local Workspace MCP Daemon with 5 Security Gates and Local Diff Approval'
	);

	let jsonLdTags = $derived.by(() => {
		if (!jsonLd) return '';
		const items = Array.isArray(jsonLd) ? jsonLd : [jsonLd];
		return items
			.map((item) => {
				const safeJson = JSON.stringify(item)
					.replace(/</g, '\\u003c')
					.replace(/\u2028/g, '\\u2028')
					.replace(/\u2029/g, '\\u2029');
				return '<script type="application/ld+json">' + safeJson + '</' + 'script>';
			})
			.join('\n');
	});
</script>

<svelte:head>
	<title>{title}</title>
	<meta name="description" content={description} />
	<meta name="robots" content={robotsContent} />
	<link rel="canonical" href={canonicalUrl} />

	{#if alternates}
		<link rel="alternate" hreflang="en" href={toAbsoluteSiteUrl(alternates.en)} />
		<link rel="alternate" hreflang="id" href={toAbsoluteSiteUrl(alternates.id)} />
		<link
			rel="alternate"
			hreflang="x-default"
			href={toAbsoluteSiteUrl(alternates.xDefault ?? alternates.en)}
		/>
	{/if}

	<meta property="og:type" content={type} />
	<meta property="og:site_name" content={SITE_NAME} />
	<meta property="og:title" content={title} />
	<meta property="og:description" content={description} />
	<meta property="og:url" content={canonicalUrl} />
	<meta property="og:locale" content={ogLocale} />
	<meta property="og:locale:alternate" content={ogLocaleAlternate} />
	<meta property="og:image" content={OG_IMAGE_URL} />
	<meta property="og:image:width" content="1280" />
	<meta property="og:image:height" content="640" />
	<meta property="og:image:alt" content={ogImageAlt} />

	<meta name="twitter:card" content="summary_large_image" />
	<meta name="twitter:title" content={title} />
	<meta name="twitter:description" content={description} />
	<meta name="twitter:image" content={OG_IMAGE_URL} />
	<meta name="twitter:image:alt" content={ogImageAlt} />

	{#if jsonLdTags}
		{@html jsonLdTags}
	{/if}
</svelte:head>
