<script lang="ts">
	import DualPortDiagram from '$lib/components/home/DualPortDiagram.svelte';
	import HeroSection from '$lib/components/home/HeroSection.svelte';
	import McpToolsSection from '$lib/components/home/McpToolsSection.svelte';
	import QuickStartSection from '$lib/components/home/QuickStartSection.svelte';
	import SecurityGatesSection from '$lib/components/home/SecurityGatesSection.svelte';
	import SupportBanner from '$lib/components/home/SupportBanner.svelte';
	import SeoHead from '$lib/components/SeoHead.svelte';
	import { buildSoftwareApplicationJsonLd } from '$lib/seo';
	import { appState } from '$lib/state.svelte';

	const homeJsonLd = buildSoftwareApplicationJsonLd();
</script>

<SeoHead
	title={appState.t.pageTitleHome}
	description={appState.t.heroSub}
	canonicalPath="/"
	lang={appState.lang}
	type="website"
	jsonLd={homeJsonLd}
/>

<HeroSection />
<DualPortDiagram />
<SecurityGatesSection />
<McpToolsSection />
<QuickStartSection />
<SupportBanner />
