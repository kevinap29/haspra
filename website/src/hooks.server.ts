import type { Handle } from '@sveltejs/kit/hooks';

export const handle: Handle = ({ event, resolve }) => {
	const pathname = event.url.pathname;
	const lang = pathname.endsWith('/id') || pathname.includes('/id/') ? 'id' : 'en';

	return resolve(event, {
		transformPageChunk: ({ html }) => html.replace('<html lang="en"', `<html lang="${lang}"`)
	});
};
