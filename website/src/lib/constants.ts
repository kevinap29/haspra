export const APP_VERSION = 'v1.1.2';

export const SITE_ORIGIN = 'https://kevinap29.github.io';
export const SITE_BASE_URL = 'https://kevinap29.github.io/haspra';
export const OG_IMAGE_URL = 'https://kevinap29.github.io/haspra/og-image.png';
export const SITE_NAME = 'Haspra';
export const AUTHOR_URL = 'https://mainapidev.web.id';

export const EXTERNAL_LINKS = {
	github: 'https://github.com/kevinap29/haspra',
	githubSponsors: 'https://github.com/sponsors/kevinap29',
	glama: 'https://glama.ai/mcp/servers/kevinap29/haspra',
	companionAgents: 'https://github.com/kevinap29/antigravity-custom-agents',
	kofi: 'https://ko-fi.com/kevinap29',
	trakteer: 'https://trakteer.id/kevinap29',
	mainapidev: 'https://mainapidev.web.id',
	portfolio: 'https://kevinap29.github.io'
} as const;

export const INSTALL_CMDS = {
	win: 'irm https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.ps1 | iex',
	unix: 'curl -fsSL https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.sh | bash'
} as const;

export const STORAGE_KEYS = {
	theme: 'haspra-theme',
	lang: 'haspra-lang'
} as const;

export const DEFAULT_DOC_SLUG = 'quick-start';
