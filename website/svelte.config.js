import adapter from '@sveltejs/adapter-static';
import { vitePreprocess } from '@sveltejs/vite-plugin-svelte';
import { mdsvex, escapeSvelte } from 'mdsvex';
import { createHighlighter } from 'shiki';

const SHIKI_LANGS = ['powershell', 'bash', 'yaml', 'nginx', 'json', 'ini', 'text'];

/** @type {Promise<import('shiki').Highlighter> | null} */
let highlighterPromise = null;

function getHighlighter() {
	if (!highlighterPromise) {
		highlighterPromise = createHighlighter({
			themes: ['github-dark-default', 'github-light-default'],
			langs: SHIKI_LANGS
		});
	}
	return highlighterPromise;
}

/** @param {string} value */
function escapeAttr(value) {
	return value
		.replace(/&/g, '&amp;')
		.replace(/"/g, '&quot;')
		.replace(/</g, '&lt;')
		.replace(/>/g, '&gt;');
}

/**
 * Custom MDsveX highlighter using Shiki dual themes (dark/light via CSS variables)
 * and Haspra's `.docs-code-block` wrapper.
 * @param {string} code
 * @param {string | undefined} lang
 */
async function highlightCode(code, lang) {
	const displayLang = (lang || 'text').trim().toLowerCase();
	const shikiLang =
		displayLang === 'caddyfile'
			? 'nginx'
			: SHIKI_LANGS.includes(displayLang)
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

/** @param {any} node */
function extractText(node) {
	if (!node) return '';
	if (node.type === 'text') return node.value || '';
	if (Array.isArray(node.children)) {
		return node.children.map(extractText).join('');
	}
	return '';
}

/** @param {string} text */
function slugify(text) {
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
	/** @param {any} tree */
	return (tree) => {
		const seenIds = new Set();

		/**
		 * @param {any} node
		 * @param {any} parent
		 * @param {number} index
		 */
		function walk(node, parent, index) {
			if (!node || typeof node !== 'object') return;

			if (node.type === 'element') {
				node.properties = node.properties || {};

				if (node.tagName === 'h2' || node.tagName === 'h3') {
					let customId = null;
					const lastChild =
						Array.isArray(node.children) && node.children.length > 0
							? node.children[node.children.length - 1]
							: null;

					if (lastChild && lastChild.type === 'text' && typeof lastChild.value === 'string') {
						const m = lastChild.value.match(/\s*\{#([a-zA-Z0-9_-]+)\}\s*$/);
						if (m) {
							customId = m[1];
							lastChild.value = lastChild.value.slice(0, m.index);
						}
					}

					const baseId = customId || node.properties.id || slugify(extractText(node)) || 'section';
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
							? node.properties.className
							: node.properties.className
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
						parent.properties.className.includes('docs-table-wrap')
					)
				) {
					const existing = Array.isArray(node.properties.className)
						? node.properties.className
						: node.properties.className
							? [node.properties.className]
							: [];
					if (!existing.includes('docs-table')) {
						node.properties.className = [...existing, 'docs-table'];
					}
					const wrapper = {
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

/** @type {import('@sveltejs/kit').Config} */
const config = {
	extensions: ['.svelte', '.md', '.svx'],
	preprocess: [
		vitePreprocess(),
		mdsvex({
			extensions: ['.md', '.svx'],
			highlight: {
				highlighter: highlightCode
			},
			rehypePlugins: [rehypeDocsEnhancer]
		})
	],
	kit: {
		adapter: adapter({
			pages: 'build',
			assets: 'build',
			fallback: '404.html',
			strict: true
		}),
		paths: {
			base: process.env.BASE_PATH ?? ''
		},
		prerender: {
			handleHttpError: 'fail',
			handleMissingId: 'fail'
		}
	}
};

export default config;
