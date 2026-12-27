// Shared Tailwind CSS v4 utility class presets for Haspra Website & Docs
// All classes are statically written so Tailwind Oxide scans and compiles them cleanly.

export const CONTAINER = 'mx-auto w-full max-w-[1240px] min-w-0 px-4 sm:px-6';

export const HERO_GLOW =
	'relative border-b border-slate-200 bg-[radial-gradient(ellipse_70%_55%_at_50%_-10%,rgba(20,184,166,0.12),transparent_70%)] dark:border-zinc-800 dark:bg-[radial-gradient(ellipse_70%_55%_at_50%_-10%,rgba(20,184,166,0.16),transparent_70%)]';

export const SECTION = 'border-b border-slate-200 py-11 sm:py-16 dark:border-zinc-800';
export const SECTION_HEAD = 'mb-7 sm:mb-9 max-w-[680px]';
export const SECTION_KICKER =
	'mb-2 font-mono text-[11.5px] font-bold tracking-[0.1em] uppercase text-teal-600 dark:text-teal-400';
export const SECTION_TITLE =
	'm-0 mb-2.5 text-[clamp(22px,4.5vw,30px)] leading-[1.2] font-bold tracking-[-0.02em] text-slate-900 dark:text-zinc-100';
export const SECTION_DESC = 'm-0 text-[15px] leading-relaxed text-slate-600 dark:text-zinc-400';

export const CARD_SHADOW =
	'shadow-[0_10px_28px_rgba(15,23,42,0.08)] dark:shadow-[0_12px_32px_rgba(0,0,0,0.45)]';

export const BTN_BASE =
	'inline-flex cursor-pointer items-center justify-center gap-[7px] rounded-lg border px-3.5 py-2 text-[13px] font-medium whitespace-nowrap transition-[background-color,border-color,color,transform] duration-150 active:enabled:translate-y-px disabled:cursor-not-allowed disabled:opacity-55';

export const BTN_DEFAULT = `${BTN_BASE} border-slate-300 bg-white text-slate-900 hover:enabled:border-slate-400 hover:enabled:bg-slate-200 dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-100 dark:hover:enabled:border-zinc-500 dark:hover:enabled:bg-obsidian-hover`;

export const BTN_PRIMARY = `${BTN_BASE} border-teal-500 bg-teal-600 text-white hover:enabled:border-teal-400 hover:enabled:bg-teal-500`;

export const BTN_SM =
	'inline-flex cursor-pointer items-center justify-center gap-1.5 rounded-md border border-slate-300 bg-white px-2.5 py-[5px] text-xs font-medium whitespace-nowrap text-slate-900 transition-[background-color,border-color,color,transform] duration-150 hover:enabled:border-slate-400 hover:enabled:bg-slate-200 active:enabled:translate-y-px disabled:cursor-not-allowed disabled:opacity-55 dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-100 dark:hover:enabled:border-zinc-500 dark:hover:enabled:bg-obsidian-hover';

export const BTN_SM_PRIMARY =
	'inline-flex cursor-pointer items-center justify-center gap-1.5 rounded-md border border-teal-500 bg-teal-600 px-2.5 py-[5px] text-xs font-medium whitespace-nowrap text-white transition-[background-color,border-color,color,transform] duration-150 hover:enabled:border-teal-400 hover:enabled:bg-teal-500 active:enabled:translate-y-px disabled:cursor-not-allowed disabled:opacity-55';

export const BTN_ICON =
	'inline-flex h-[34px] w-[34px] shrink-0 cursor-pointer items-center justify-center rounded-md border border-slate-300 bg-white p-0 text-slate-900 transition-[background-color,border-color,color] duration-150 hover:enabled:border-slate-400 hover:enabled:bg-slate-200 disabled:cursor-not-allowed disabled:opacity-55 dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-100 dark:hover:enabled:border-zinc-500 dark:hover:enabled:bg-obsidian-hover';

export const BTN_SPONSORS = `${BTN_BASE} border-pink-600 bg-pink-600 text-white hover:enabled:border-pink-500 hover:enabled:bg-pink-500`;
export const BTN_KOFI = `${BTN_BASE} border-[#ff5e5b] bg-[#ff5e5b] text-white hover:enabled:border-[#e94b48] hover:enabled:bg-[#e94b48]`;
export const BTN_TRAKTEER = `${BTN_BASE} border-[#be1e2d] bg-[#be1e2d] text-white hover:enabled:border-[#a51825] hover:enabled:bg-[#a51825]`;

export const PILL_BASE =
	'inline-flex max-w-full items-center gap-1.5 rounded-full border px-[9px] py-[3px] text-[11px] font-semibold whitespace-nowrap';
export const PILL_NEUTRAL = `${PILL_BASE} border-slate-300 bg-slate-100 text-slate-600 dark:border-zinc-700 dark:bg-obsidian-elevated dark:text-zinc-400`;
export const PILL_TEAL = `${PILL_BASE} border-teal-500/40 bg-teal-500/12 text-teal-600 dark:text-teal-400`;
export const PILL_EMERALD = `${PILL_BASE} border-emerald-500/40 bg-emerald-500/12 text-emerald-700 dark:text-emerald-400`;
export const PILL_AMBER = `${PILL_BASE} border-amber-500/40 bg-amber-500/12 text-amber-700 dark:text-amber-400`;
export const PILL_ROSE = `${PILL_BASE} border-rose-600/45 bg-rose-600/14 text-rose-600 dark:text-rose-400`;
export const PILL_SKY = `${PILL_BASE} border-sky-400/40 bg-sky-400/12 text-sky-700 dark:text-sky-400`;

export function pillToneClass(tone: string): string {
	switch (tone) {
		case 'pill-teal':
			return PILL_TEAL;
		case 'pill-emerald':
			return PILL_EMERALD;
		case 'pill-amber':
			return PILL_AMBER;
		case 'pill-rose':
			return PILL_ROSE;
		case 'pill-sky':
			return PILL_SKY;
		default:
			return PILL_NEUTRAL;
	}
}

export const KBD_BADGE =
	'inline-flex items-center rounded border border-slate-300 bg-slate-100 px-[5px] py-px font-mono text-[10.5px] font-medium text-slate-500 dark:border-zinc-700 dark:bg-obsidian-elevated dark:text-zinc-400';

export const MODAL_DIALOG = `m-auto max-h-[85vh] w-[min(560px,calc(100vw-24px))] overflow-hidden rounded-2xl border border-slate-300 bg-white p-0 text-slate-900 ${CARD_SHADOW} dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-100`;

export const INLINE_CODE =
	'rounded border border-slate-200 bg-slate-100 px-[5px] py-px font-mono text-xs [overflow-wrap:anywhere] text-teal-600 dark:border-zinc-800 dark:bg-obsidian-code dark:text-teal-400';
