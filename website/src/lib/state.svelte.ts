import { browser } from '$app/environment';
import { STORAGE_KEYS } from './constants';
import { I18N, type Lang, type Theme } from './i18n';

class AppState {
	lang = $state<Lang>('en');
	theme = $state<Theme>('dark');
	toastMessage = $state<string | null>(null);
	searchOpen = $state(false);
	supportOpen = $state(false);
	mobileMenuOpen = $state(false);

	private toastTimer: ReturnType<typeof setTimeout> | null = null;

	get t() {
		return I18N[this.lang];
	}

	initFromBrowser(routeLang?: Lang) {
		if (!browser) return;
		try {
			const savedTheme = localStorage.getItem(STORAGE_KEYS.theme);
			if (savedTheme === 'light' || savedTheme === 'dark') {
				this.theme = savedTheme;
			}
			if (routeLang === 'en' || routeLang === 'id') {
				this.lang = routeLang;
				localStorage.setItem(STORAGE_KEYS.lang, routeLang);
			} else {
				const savedLang = localStorage.getItem(STORAGE_KEYS.lang);
				if (savedLang === 'en' || savedLang === 'id') {
					this.lang = savedLang;
				}
			}
		} catch {
			if (routeLang === 'en' || routeLang === 'id') {
				this.lang = routeLang;
			}
		}
		this.applyDomAttributes();
	}

	setLang(nextLang: Lang) {
		this.lang = nextLang;
		if (browser) {
			document.documentElement.lang = nextLang;
			try {
				localStorage.setItem(STORAGE_KEYS.lang, nextLang);
			} catch {
				// Ignore storage restrictions
			}
		}
	}

	setTheme(nextTheme: Theme) {
		this.theme = nextTheme;
		if (browser) {
			document.documentElement.setAttribute('data-theme', nextTheme);
			try {
				localStorage.setItem(STORAGE_KEYS.theme, nextTheme);
			} catch {
				// Ignore storage restrictions
			}
		}
	}

	toggleTheme() {
		this.setTheme(this.theme === 'dark' ? 'light' : 'dark');
	}

	showToast(message: string) {
		this.toastMessage = message;
		if (this.toastTimer) {
			clearTimeout(this.toastTimer);
		}
		this.toastTimer = setTimeout(() => {
			this.toastMessage = null;
			this.toastTimer = null;
		}, 2200);
	}

	disposeToast() {
		if (this.toastTimer) {
			clearTimeout(this.toastTimer);
			this.toastTimer = null;
		}
	}

	async copyText(text: string) {
		if (!browser) return;
		const toast = this.t.copiedToast;
		if (navigator.clipboard && navigator.clipboard.writeText) {
			try {
				await navigator.clipboard.writeText(text);
				this.showToast(toast);
				return;
			} catch {
				// Fall through to legacy textarea copy
			}
		}
		const ta = document.createElement('textarea');
		ta.value = text;
		ta.style.position = 'fixed';
		ta.style.opacity = '0';
		document.body.appendChild(ta);
		ta.select();
		try {
			document.execCommand('copy');
		} catch {
			// Ignore unsupported execCommand
		}
		document.body.removeChild(ta);
		this.showToast(toast);
	}

	private applyDomAttributes() {
		if (!browser) return;
		document.documentElement.setAttribute('data-theme', this.theme);
		document.documentElement.lang = this.lang;
	}
}

export const appState = new AppState();
