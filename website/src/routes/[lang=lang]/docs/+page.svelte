<script lang="ts">
	import DocsShell from '$lib/components/DocsShell.svelte';
	import type { PageData } from './$types';

	interface Props {
		data: PageData;
	}

	let { data }: Props = $props();
</script>

<svelte:head>
	<title>{data.doc.meta.title} — Haspra Docs</title>
	<meta name="description" content={data.doc.meta.lead} />
</svelte:head>

<DocsShell doc={data.doc} />
