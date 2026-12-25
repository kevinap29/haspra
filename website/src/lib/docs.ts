import type { Component } from 'svelte';
import type { Lang } from './i18n';

export type DocGroupId = 'getting-started' | 'arch-sec' | 'ops-clients' | 'reference';

export interface DocHeading {
	id: string;
	text: string;
	level: 2 | 3;
}

export interface DocFrontmatter {
	slug: string;
	group: DocGroupId;
	title: string;
	lead: string;
	headings: DocHeading[];
	keywords?: string[];
}

interface DocModule {
	default: Component;
	metadata: DocFrontmatter;
}

export interface DocGroupDef {
	id: DocGroupId;
	label: Record<Lang, string>;
	pages: string[];
}

export const DOCS_GROUPS: DocGroupDef[] = [
	{
		id: 'getting-started',
		label: { en: 'Getting Started', id: 'Memulai' },
		pages: ['quick-start', 'installation-update']
	},
	{
		id: 'arch-sec',
		label: { en: 'Architecture & Security', id: 'Arsitektur & Keamanan' },
		pages: ['architecture-security', 'admin-dashboard']
	},
	{
		id: 'ops-clients',
		label: { en: 'Operations & Clients', id: 'Operasional & Klien' },
		pages: ['proxy-tunnel', 'mcp-clients']
	},
	{
		id: 'reference',
		label: { en: 'Reference', id: 'Referensi' },
		pages: ['mcp-tools', 'cli-troubleshooting']
	}
];

export const DOCS_ORDER: string[] = DOCS_GROUPS.flatMap((g) => g.pages);

const docModules = import.meta.glob<DocModule>('../content/docs/*/*.md', { eager: true });

function resolveModule(lang: Lang, slug: string): DocModule | null {
	const key = `../content/docs/${lang}/${slug}.md`;
	return docModules[key] ?? null;
}

export interface ResolvedDocPage {
	lang: Lang;
	slug: string;
	component: Component;
	meta: DocFrontmatter;
	groupLabel: string;
	prev: { slug: string; title: string } | null;
	next: { slug: string; title: string } | null;
}

export function getDocPage(lang: Lang, slug: string): ResolvedDocPage | null {
	const mod = resolveModule(lang, slug);
	if (!mod) return null;

	const idx = DOCS_ORDER.indexOf(slug);
	const prevSlug = idx > 0 ? DOCS_ORDER[idx - 1] : null;
	const nextSlug = idx >= 0 && idx < DOCS_ORDER.length - 1 ? DOCS_ORDER[idx + 1] : null;

	const prevMod = prevSlug ? resolveModule(lang, prevSlug) : null;
	const nextMod = nextSlug ? resolveModule(lang, nextSlug) : null;
	const group = DOCS_GROUPS.find((g) => g.id === mod.metadata.group);

	return {
		lang,
		slug,
		component: mod.default,
		meta: mod.metadata,
		groupLabel: group ? group.label[lang] : 'Docs',
		prev: prevSlug && prevMod ? { slug: prevSlug, title: prevMod.metadata.title } : null,
		next: nextSlug && nextMod ? { slug: nextSlug, title: nextMod.metadata.title } : null
	};
}

export interface SidebarGroup {
	id: DocGroupId;
	label: string;
	items: { slug: string; title: string }[];
}

export function getSidebarGroups(lang: Lang): SidebarGroup[] {
	return DOCS_GROUPS.map((group) => ({
		id: group.id,
		label: group.label[lang],
		items: group.pages
			.map((slug) => {
				const mod = resolveModule(lang, slug);
				return mod ? { slug, title: mod.metadata.title } : null;
			})
			.filter((item): item is { slug: string; title: string } => item !== null)
	}));
}

export interface SearchMatch {
	slug: string;
	headingId: string | null;
	title: string;
	sub: string;
}

export function searchDocs(lang: Lang, query: string): SearchMatch[] {
	const q = query.trim().toLowerCase();
	const matches: SearchMatch[] = [];

	for (const slug of DOCS_ORDER) {
		const mod = resolveModule(lang, slug);
		if (!mod) continue;

		const { title, lead, headings = [], keywords = [] } = mod.metadata;
		const keywordsText = keywords.join(' ').toLowerCase();

		if (
			!q ||
			title.toLowerCase().includes(q) ||
			lead.toLowerCase().includes(q) ||
			keywordsText.includes(q)
		) {
			matches.push({ slug, headingId: null, title, sub: lead });
		}

		if (q) {
			for (const h of headings) {
				if (h.text.toLowerCase().includes(q)) {
					matches.push({
						slug,
						headingId: h.id,
						title: `${title} › ${h.text}`,
						sub: lead
					});
				}
			}
		}
	}

	return q ? matches.slice(0, 12) : matches.slice(0, 8);
}
