<script lang="ts">
	import DualPortDiagram from '$lib/components/home/DualPortDiagram.svelte';
	import HeroSection from '$lib/components/home/HeroSection.svelte';
	import McpToolsSection from '$lib/components/home/McpToolsSection.svelte';
	import QuickStartSection from '$lib/components/home/QuickStartSection.svelte';
	import SecurityGatesSection from '$lib/components/home/SecurityGatesSection.svelte';
	import SupportBanner from '$lib/components/home/SupportBanner.svelte';
	import { appState } from '$lib/state.svelte';
</script>

<svelte:head>
	<title>{appState.t.pageTitleHome}</title>
	<meta name="description" content={appState.t.heroSub} />
</svelte:head>

<HeroSection />
<DualPortDiagram />
<SecurityGatesSection />
<McpToolsSection />
<QuickStartSection />
<SupportBanner />
