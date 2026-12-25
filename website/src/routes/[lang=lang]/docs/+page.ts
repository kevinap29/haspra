import { error } from '@sveltejs/kit';
import { DEFAULT_DOC_SLUG } from '#lib/constants.ts';
import { getDocPage } from '#lib/docs.ts';
import type { EntryGenerator, PageLoad } from './$types';

export const entries: EntryGenerator = () => [{ lang: 'en' }, { lang: 'id' }];

export const load: PageLoad = ({ params }) => {
	const doc = getDocPage(params.lang, DEFAULT_DOC_SLUG);
	if (!doc) {
		error(404, 'Documentation page not found');
	}
	return { doc };
};
