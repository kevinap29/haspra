<script lang="ts">
	import '../app.css';
	import type { Snippet } from 'svelte';
	import { page } from '$app/state';
	import Footer from '#lib/components/Footer.svelte';
	import Navbar from '#lib/components/Navbar.svelte';
	import SearchModal from '#lib/components/SearchModal.svelte';
	import SupportModal from '#lib/components/SupportModal.svelte';
	import Toast from '#lib/components/Toast.svelte';
	import type { Lang } from '#lib/i18n.ts';
	import { appState } from '#lib/state.svelte.ts';

	interface Props {
		children: Snippet;
	}

	let { children }: Props = $props();

	let initialized = false;

	$effect(() => {
		if (!initialized) {
			initialized = true;
			const paramLang = page.params.lang;
			const routeLang: Lang | undefined =
				paramLang === 'en' || paramLang === 'id' ? paramLang : undefined;
			appState.initFromBrowser(routeLang);
		}
		return () => {
			appState.disposeToast();
		};
	});
</script>

<Navbar />

<main>
	{@render children()}
</main>

<Footer />
<SearchModal />
<SupportModal />
<Toast />
