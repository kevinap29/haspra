import { defineParams } from '@sveltejs/kit/params';

export const params = defineParams({
	lang: (param): 'en' | 'id' | undefined => {
		if (param === 'en' || param === 'id') {
			return param;
		}
		return undefined;
	}
});
