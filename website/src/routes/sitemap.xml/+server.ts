import { DEFAULT_DOC_SLUG } from '#lib/constants.ts';
import { DOCS_ORDER } from '#lib/docs.ts';
import { toAbsoluteSiteUrl } from '#lib/seo.ts';
import type { RequestHandler } from './$types';

export const prerender = true;
export const trailingSlash = 'never';

function escapeXml(value: string): string {
	return value
		.replace(/&/g, '&amp;')
		.replace(/</g, '&lt;')
		.replace(/>/g, '&gt;')
		.replace(/"/g, '&quot;')
		.replace(/'/g, '&apos;');
}

export const GET: RequestHandler = () => {
	const entries: string[] = [];

	entries.push(
		`  <url>\n` +
			`    <loc>${escapeXml(toAbsoluteSiteUrl('/'))}</loc>\n` +
			`    <changefreq>weekly</changefreq>\n` +
			`    <priority>1.0</priority>\n` +
			`  </url>`
	);

	entries.push(
		`  <url>\n` +
			`    <loc>${escapeXml(toAbsoluteSiteUrl('/changelog/'))}</loc>\n` +
			`    <changefreq>weekly</changefreq>\n` +
			`    <priority>0.9</priority>\n` +
			`  </url>`
	);

	entries.push(
		`  <url>\n` +
			`    <loc>${escapeXml(toAbsoluteSiteUrl('/demo/'))}</loc>\n` +
			`    <changefreq>monthly</changefreq>\n` +
			`    <priority>0.8</priority>\n` +
			`  </url>`
	);

	const langs = ['en', 'id'] as const;
	for (const lang of langs) {
		for (const slug of DOCS_ORDER) {
			const loc = toAbsoluteSiteUrl(`/${lang}/docs/${slug}/`);
			const enUrl = toAbsoluteSiteUrl(`/en/docs/${slug}/`);
			const idUrl = toAbsoluteSiteUrl(`/id/docs/${slug}/`);
			const priority = slug === DEFAULT_DOC_SLUG ? '0.9' : '0.8';

			entries.push(
				`  <url>\n` +
					`    <loc>${escapeXml(loc)}</loc>\n` +
					`    <xhtml:link rel="alternate" hreflang="en" href="${escapeXml(enUrl)}" />\n` +
					`    <xhtml:link rel="alternate" hreflang="id" href="${escapeXml(idUrl)}" />\n` +
					`    <xhtml:link rel="alternate" hreflang="x-default" href="${escapeXml(enUrl)}" />\n` +
					`    <changefreq>weekly</changefreq>\n` +
					`    <priority>${priority}</priority>\n` +
					`  </url>`
			);
		}
	}

	const xml =
		`<?xml version="1.0" encoding="UTF-8"?>\n` +
		`<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:xhtml="http://www.w3.org/1999/xhtml">\n` +
		`${entries.join('\n')}\n` +
		`</urlset>\n`;

	return new Response(xml, {
		headers: {
			'Content-Type': 'application/xml; charset=utf-8'
		}
	});
};
