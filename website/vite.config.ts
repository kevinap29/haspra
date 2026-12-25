import process from 'node:process';
import adapter from '@sveltejs/adapter-static';
import { sveltekit } from '@sveltejs/kit/vite';
import { vitePreprocess } from '@sveltejs/vite-plugin-svelte';
import tailwindcss from '@tailwindcss/vite';
import { escapeSvelte, mdsvex } from 'mdsvex';
import { createHighlighter, type Highlighter } from 'shiki';
import type { PreprocessorGroup } from 'svelte/compiler';
import { defineConfig } from 'vite';

const SHIKI_LANGS = ['powershell', 'bash', 'yaml', 'nginx', 'json', 'ini', 'text'] as const;

let highlighterPromise: Promise<Highlighter> | null = null;

function getHighlighter(): Promise<Highlighter> {
	if (!highlighterPromise) {
		highlighterPromise = createHighlighter({
			themes: ['github-dark-default', 'github-light-default'],
			langs: [...SHIKI_LANGS]
		});
	}
	return highlighterPromise;
}

function escapeAttr(value: string): string {
	return value
		.replace(/&/g, '&amp;')
		.replace(/"/g, '&quot;')
		.replace(/</g, '&lt;')
		.replace(/>/g, '&gt;');
}

/**
 * Custom MDsveX highlighter using Shiki dual themes (dark/light via CSS variables)
 * and Haspra's `.docs-code-block` wrapper.
 */
async function highlightCode(code: string, lang?: string | null): Promise<string> {
	const displayLang = (lang || 'text').trim().toLowerCase();
	const shikiLang =
		displayLang === 'caddyfile'
			? 'nginx'
			: (SHIKI_LANGS as readonly string[]).includes(displayLang)
				? displayLang
				: 'text';

	const highlighter = await getHighlighter();
	const html = highlighter.codeToHtml(code.trimEnd(), {
		lang: shikiLang,
		themes: {
			dark: 'github-dark-default',
			light: 'github-light-default'
		},
		defaultColor: false
	});

	const preEnhanced = html
		.replace('<pre class="shiki', '<pre class="docs-code-pre shiki')
		.replace(' tabindex="0"', '');
	const wrapped =
		`<div class="docs-code-block" data-lang="${escapeAttr(displayLang)}">` +
		`<div class="docs-code-head"><span class="docs-code-lang">${escapeAttr(displayLang)}</span></div>` +
		`${preEnhanced}` +
		`</div>`;

	return escapeSvelte(wrapped);
}

interface HastNode {
	type?: string;
	tagName?: string;
	value?: string;
	properties?: Record<string, unknown>;
	children?: HastNode[];
}

function extractText(node: HastNode | null | undefined): string {
	if (!node) return '';
	if (node.type === 'text') return node.value || '';
	if (Array.isArray(node.children)) {
		return node.children.map(extractText).join('');
	}
	return '';
}

function slugify(text: string): string {
	return text
		.toLowerCase()
		.replace(/[^a-z0-9\s-]/g, '')
		.trim()
		.replace(/\s+/g, '-')
		.replace(/-+/g, '-');
}

/**
 * Lightweight zero-dep Rehype plugin for Haspra docs:
 * 1. Supports `{#custom-id}` on h2/h3 headings or auto-generates deterministic IDs
 * 2. Adds `target="_blank" rel="noopener noreferrer" class="doc-link"` to external links
 * 3. Wraps `<table>` inside `<div class="docs-table-wrap">` with class `docs-table`
 */
function rehypeDocsEnhancer() {
	return (tree: HastNode) => {
		const seenIds = new Set<string>();

		function walk(node: HastNode | undefined, parent: HastNode | null, index: number): void {
			if (!node || typeof node !== 'object') return;

			if (node.type === 'element') {
				node.properties = node.properties || {};

				if (node.tagName === 'h2' || node.tagName === 'h3') {
					let customId: string | null = null;
					const lastChild =
						Array.isArray(node.children) && node.children.length > 0
							? node.children[node.children.length - 1]
							: null;

					if (lastChild && lastChild.type === 'text' && typeof lastChild.value === 'string') {
						const m = lastChild.value.match(/\s*\{#([a-zA-Z0-9_-]+)\}\s*$/);
						if (m && m.index !== undefined) {
							customId = m[1];
							lastChild.value = lastChild.value.slice(0, m.index);
						}
					}

					const existingId =
						typeof node.properties.id === 'string' ? node.properties.id : '';
					const baseId = customId || existingId || slugify(extractText(node)) || 'section';
					let uniqueId = baseId;
					let counter = 2;
					while (seenIds.has(uniqueId)) {
						uniqueId = `${baseId}-${counter++}`;
					}
					seenIds.add(uniqueId);
					node.properties.id = uniqueId;
				} else if (node.tagName === 'a') {
					const href = String(node.properties.href || '');
					if (href.startsWith('https://') || href.startsWith('http://')) {
						node.properties.target = '_blank';
						node.properties.rel = 'noopener noreferrer';
						const existing = Array.isArray(node.properties.className)
							? (node.properties.className as string[])
							: typeof node.properties.className === 'string'
								? [node.properties.className]
								: [];
						if (!existing.includes('doc-link')) {
							node.properties.className = [...existing, 'doc-link'];
						}
					}
				} else if (
					node.tagName === 'table' &&
					parent &&
					Array.isArray(parent.children) &&
					!(
						parent.type === 'element' &&
						parent.tagName === 'div' &&
						Array.isArray(parent.properties?.className) &&
						(parent.properties.className as string[]).includes('docs-table-wrap')
					)
				) {
					const existing = Array.isArray(node.properties.className)
						? (node.properties.className as string[])
						: typeof node.properties.className === 'string'
							? [node.properties.className]
							: [];
					if (!existing.includes('docs-table')) {
						node.properties.className = [...existing, 'docs-table'];
					}
					const wrapper: HastNode = {
						type: 'element',
						tagName: 'div',
						properties: { className: ['docs-table-wrap'] },
						children: [node]
					};
					parent.children[index] = wrapper;
					return;
				}
			}

			if (Array.isArray(node.children)) {
				for (let i = 0; i < node.children.length; i++) {
					walk(node.children[i], node, i);
				}
			}
		}

		walk(tree, null, -1);
	};
}

/**
 * Rewrites mdsvex 0.12.x's generated `<script context="module">` frontmatter wrapper
 * to Svelte 5's `<script module>` syntax so builds stay warning-free.
 */
function mdsvexModuleScriptFix(): PreprocessorGroup {
	return {
		name: 'mdsvex-module-script-fix',
		markup({ content, filename }) {
			if (!filename) return;
			const cleanFilename = filename.split('?', 1)[0];
			if (!cleanFilename.endsWith('.md') && !cleanFilename.endsWith('.svx')) {
				return;
			}
			const updated = content.replace(
				/^(\s*)<script\s+context=["']module["']>/,
				'$1<script module>'
			);
			if (updated !== content) {
				return { code: updated };
			}
		}
	};
}

const rawBasePath = process.env.BASE_PATH ?? '';
const basePath: '' | `/${string}` = rawBasePath.startsWith('/')
	? (rawBasePath as `/${string}`)
	: '';

export default defineConfig({
	plugins: [
		tailwindcss(),
		sveltekit({
			extensions: ['.svelte', '.md', '.svx'],
			preprocess: [
				vitePreprocess(),
				mdsvex({
					extensions: ['.md', '.svx'],
					highlight: {
						highlighter: highlightCode
					},
					rehypePlugins: [rehypeDocsEnhancer]
				}),
				mdsvexModuleScriptFix()
			],
			adapter: adapter({
				pages: 'build',
				assets: 'build',
				fallback: '404.html',
				strict: true
			}),
			paths: {
				base: basePath
			},
			prerender: {
				handleHttpError: 'fail',
				handleMissingId: 'fail'
			}
		})
	]
});
