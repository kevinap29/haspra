import { asset, resolve } from '$app/paths';
import { DEFAULT_DOC_SLUG } from './constants.ts';
import type { Lang } from './i18n.ts';

function withTrailingSlash(path: string): string {
	if (!path || path === '.' || path === './') return path || './';
	const [pathname, hash] = path.split('#');
	const normalized = pathname.endsWith('/') ? pathname : `${pathname}/`;
	return hash !== undefined ? `${normalized}#${hash}` : normalized;
}

export function homeHref(): string {
	return withTrailingSlash(resolve('/'));
}

export function changelogHref(): string {
	return withTrailingSlash(resolve('/changelog'));
}

export function demoHref(): string {
	return withTrailingSlash(resolve('/demo'));
}

export function demoAssetHref(): string {
	return asset('demo.html');
}

export function docHref(
	lang: Lang,
	slug: string = DEFAULT_DOC_SLUG,
	headingId?: string | null
): string {
	const base = withTrailingSlash(resolve('/[lang=lang]/docs/[slug]', { lang, slug }));
	return headingId ? `${base}#${headingId}` : base;
}
