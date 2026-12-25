<script lang="ts">
	import type { Snippet } from 'svelte';

	interface Props {
		tone?: 'info' | 'warn';
		title: string;
		children: Snippet;
	}

	let { tone = 'info', title, children }: Props = $props();
</script>

<div
	class="my-4 rounded-lg border-l-[3px] px-4 py-3 text-[13.5px] text-slate-600 dark:text-zinc-400 [&_p:last-child]:mb-0 {tone ===
	'warn'
		? 'border-l-amber-500 bg-amber-500/9'
		: 'border-l-teal-500 bg-teal-500/8'}"
>
	<div class="mb-1 font-bold text-slate-900 dark:text-zinc-100">{title}</div>
	<div>{@render children()}</div>
</div>
