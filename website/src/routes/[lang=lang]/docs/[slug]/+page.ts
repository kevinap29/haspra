import { error } from '@sveltejs/kit';
import { DOCS_ORDER, getDocPage } from '#lib/docs.ts';
import type { EntryGenerator, PageLoad } from './$types';

export const entries: EntryGenerator = () => {
	const langs = ['en', 'id'] as const;
	return langs.flatMap((lang) => DOCS_ORDER.map((slug) => ({ lang, slug })));
};

export const load: PageLoad = ({ params }) => {
	const doc = getDocPage(params.lang, params.slug);
	if (!doc) {
		error(404, 'Documentation page not found');
	}
	return { doc };
};
