<script lang="ts">
	interface Props {
		class?: string;
	}

	let { class: className = 'h-[26px] w-[26px] shrink-0 text-teal-600 dark:text-teal-400' }: Props =
		$props();
</script>

<svg
	class={className}
	viewBox="0 0 24 24"
	fill="none"
	stroke="currentColor"
	stroke-width="1.9"
	stroke-linecap="round"
	stroke-linejoin="round"
	aria-hidden="true"
>
	<rect x="2" y="5.5" width="5.5" height="13" rx="1.5" />
	<circle cx="4.75" cy="9.25" r="0.9" fill="currentColor" stroke="none" />
	<circle cx="4.75" cy="14.75" r="0.9" fill="currentColor" stroke="none" />
	<path d="M7.5 8.5h10a3.5 3.5 0 0 1 0 7h-10" />
	<path d="M16.5 5.5v3M16.5 15.5v3" />
	<circle cx="16.5" cy="12" r="1.65" />
</svg>
