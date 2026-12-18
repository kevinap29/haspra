<script lang="ts">
	import type { Snippet } from 'svelte';

	interface Props {
		tone?: 'info' | 'warn';
		title: string;
		children: Snippet;
	}

	let { tone = 'info', title, children }: Props = $props();
</script>

<div class={['docs-callout', { warn: tone === 'warn' }]}>
	<div class="docs-callout-title">{title}</div>
	<div>{@render children()}</div>
</div>
