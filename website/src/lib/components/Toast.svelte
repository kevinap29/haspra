<script lang="ts">
	import { appState } from '$lib/state.svelte';
</script>

{#if appState.toastMessage}
	<div class="toast" role="status" aria-live="polite">
		{appState.toastMessage}
	</div>
{/if}
