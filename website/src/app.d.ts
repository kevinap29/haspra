// See https://svelte.dev/docs/kit/types#app.d.ts
// for information about these interfaces
declare global {
	namespace App {
		// interface Error {}
		// interface Locals {}
		// interface PageData {}
		// interface PageState {}
		// interface Platform {}
	}
}

declare module '*.md' {
	import type { Component } from 'svelte';
	export interface DocHeading {
		id: string;
		text: string;
		level: 2 | 3;
	}
	export interface DocFrontmatter {
		slug: string;
		group: 'getting-started' | 'arch-sec' | 'ops-clients' | 'reference';
		title: string;
		lead: string;
		headings: DocHeading[];
		keywords?: string[];
	}
	export const metadata: DocFrontmatter;
	const component: Component;
	export default component;
}

export {};
