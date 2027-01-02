export const APP_VERSION = 'v1.1.5';

export const SITE_ORIGIN = 'https://kevinap29.github.io';
export const SITE_BASE_URL = 'https://kevinap29.github.io/haspra';
export const OG_IMAGE_URL = 'https://kevinap29.github.io/haspra/og-image.png';
export const SITE_NAME = 'Haspra';
export const AUTHOR_URL = 'https://mainapidev.web.id';

export const EXTERNAL_LINKS = {
	github: 'https://github.com/kevinap29/haspra',
	githubSponsors: 'https://github.com/sponsors/kevinap29',
	glama: 'https://glama.ai/mcp/servers/kevinap29/haspra',
	vaultra: 'https://kevinap29.github.io/vaultra',
	muara: 'https://github.com/kevinap29/muara',
	companionAgents: 'https://github.com/kevinap29/antigravity-custom-agents',
	kofi: 'https://ko-fi.com/kevinap29',
	trakteer: 'https://trakteer.id/kevinap29',
	mainapidev: 'https://mainapidev.web.id',
	portfolio: 'https://kevinap29.github.io'
} as const;

export const INSTALL_CMDS = {
	win: 'irm https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.ps1 | iex',
	unix: 'curl -fsSL https://raw.githubusercontent.com/kevinap29/haspra/main/scripts/install.sh | bash',
	docker: 'docker run -i --rm -v haspra-data:/home/haspra/.config/haspra ghcr.io/kevinap29/haspra:1.1.5',
	stdio: 'haspra --stdio'
} as const;

export type InstallTabId = 'win' | 'unix' | 'docker' | 'stdio';

export interface InstallSnippet {
	id: InstallTabId;
	label: string;
	badge: string;
	cmd: string;
}

export const INSTALL_SNIPPETS: readonly InstallSnippet[] = [
	{
		id: 'win',
		label: 'Windows',
		badge: 'SHA-256 Verified',
		cmd: INSTALL_CMDS.win
	},
	{
		id: 'unix',
		label: 'Linux / macOS',
		badge: 'SHA-256 Verified',
		cmd: INSTALL_CMDS.unix
	},
	{
		id: 'docker',
		label: 'Docker',
		badge: 'GHCR · OCI --stdio',
		cmd: INSTALL_CMDS.docker
	},
	{
		id: 'stdio',
		label: 'Local --stdio',
		badge: 'Logs -> stderr',
		cmd: INSTALL_CMDS.stdio
	}
] as const;

export const STORAGE_KEYS = {
	theme: 'haspra-theme',
	lang: 'haspra-lang'
} as const;

export const DEFAULT_DOC_SLUG = 'quick-start';
