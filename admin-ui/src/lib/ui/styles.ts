// Shared Tailwind CSS v4 utility class presets for Haspra Admin UI (:5101)
// Keep all classes statically written here so Tailwind Oxide scans and compiles them cleanly.

export const BTN_BASE =
	'inline-flex items-center justify-center gap-1.5 rounded-md border px-2.5 py-[5px] text-xs font-medium whitespace-nowrap cursor-pointer transition-[background-color,border-color,opacity] duration-150 disabled:opacity-45 disabled:cursor-not-allowed';

export const BTN_DEFAULT = `${BTN_BASE} border-slate-300 bg-white text-slate-900 hover:enabled:bg-slate-200 dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-100 dark:hover:enabled:bg-obsidian-hover`;

export const BTN_XS =
	'inline-flex items-center justify-center gap-1.5 rounded-md border border-slate-300 bg-white px-2 py-[3px] text-[11px] font-medium whitespace-nowrap text-slate-900 cursor-pointer transition-[background-color,border-color,opacity] duration-150 hover:enabled:bg-slate-200 disabled:opacity-45 disabled:cursor-not-allowed dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-100 dark:hover:enabled:bg-obsidian-hover';

export const BTN_ICON = `${BTN_DEFAULT} min-h-[30px] min-w-[30px] px-[7px] py-[5px] [&_svg]:shrink-0`;

export const BTN_XS_ICON = `${BTN_XS} min-h-[26px] min-w-[26px] px-1.5 py-[3px]`;

export const BTN_TEAL = `${BTN_BASE} border-teal-500 bg-teal-600 text-white hover:enabled:bg-teal-700`;

export const BTN_XS_TEAL =
	'inline-flex items-center justify-center gap-1.5 rounded-md border border-teal-500 bg-teal-600 px-2 py-[3px] text-[11px] font-medium whitespace-nowrap text-white cursor-pointer transition-[background-color,border-color,opacity] duration-150 hover:enabled:bg-teal-700 disabled:opacity-45 disabled:cursor-not-allowed';

export const BTN_EMERALD = `${BTN_BASE} border-emerald-500 bg-emerald-600 text-white hover:enabled:bg-emerald-700`;

export const BTN_ROSE = `${BTN_BASE} border-rose-500 bg-rose-600 text-white hover:enabled:bg-rose-700`;

export const BTN_XS_ROSE =
	'inline-flex items-center justify-center gap-1.5 rounded-md border border-rose-500 bg-rose-600 px-2 py-[3px] text-[11px] font-medium whitespace-nowrap text-white cursor-pointer transition-[background-color,border-color,opacity] duration-150 hover:enabled:bg-rose-700 disabled:opacity-45 disabled:cursor-not-allowed';

export const BTN_ROSE_OUTLINE = `${BTN_BASE} border-rose-600/55 bg-transparent text-rose-700 hover:enabled:border-rose-600 hover:enabled:bg-rose-600/12 dark:text-rose-400`;

export const BTN_XS_ROSE_OUTLINE =
	'inline-flex items-center justify-center gap-1.5 rounded-md border border-rose-600/55 bg-transparent px-2 py-[3px] text-[11px] font-medium whitespace-nowrap text-rose-700 cursor-pointer transition-[background-color,border-color,opacity] duration-150 hover:enabled:border-rose-600 hover:enabled:bg-rose-600/12 disabled:opacity-45 disabled:cursor-not-allowed dark:text-rose-400';

export const BTN_PAUSED = `${BTN_BASE} border-rose-400 bg-rose-600 text-white animate-pulse-rose hover:enabled:bg-rose-700`;

export const INPUT_BASE =
	'min-w-0 max-w-full rounded-md border border-slate-300 bg-slate-50 px-[9px] py-[5px] text-xs text-slate-900 placeholder:text-slate-500 disabled:opacity-55 dark:border-zinc-700 dark:bg-obsidian-canvas dark:text-zinc-100 dark:placeholder:text-zinc-500';

export const SELECT_BASE =
	'min-w-0 max-w-full rounded-md border border-slate-300 bg-slate-50 px-[9px] py-[5px] text-xs text-slate-900 disabled:opacity-55 dark:border-zinc-700 dark:bg-obsidian-canvas dark:text-zinc-100';

export const PILL_BASE =
	'inline-flex max-w-full items-center gap-1.5 overflow-hidden text-ellipsis whitespace-nowrap rounded-full border border-slate-200 bg-slate-100 px-[9px] py-[3px] text-[11px] font-medium text-slate-700 dark:border-zinc-800 dark:bg-obsidian-elevated dark:text-zinc-300';

export const BADGE_BASE =
	'inline-flex max-w-full items-center gap-1 rounded border px-1.5 py-px text-[10px] font-bold tracking-[0.02em] uppercase max-[480px]:whitespace-normal max-[480px]:break-words max-[480px]:leading-[1.3] min-[481px]:whitespace-nowrap';

export const BADGE_TEAL = `${BADGE_BASE} border-teal-500/35 bg-teal-500/18 text-teal-700 dark:text-teal-400`;
export const BADGE_EMERALD = `${BADGE_BASE} border-emerald-500/35 bg-emerald-500/18 text-emerald-700 dark:text-emerald-400`;
export const BADGE_AMBER = `${BADGE_BASE} border-amber-500/35 bg-amber-500/18 text-amber-700 dark:text-amber-400`;
export const BADGE_ROSE = `${BADGE_BASE} border-rose-600/45 bg-rose-600/20 text-rose-700 dark:text-rose-400`;
export const BADGE_ROSE_SOLID = `${BADGE_BASE} border-rose-400 bg-rose-600 text-white`;
export const BADGE_SKY = `${BADGE_BASE} border-sky-400/35 bg-sky-400/16 text-sky-700 dark:text-sky-400`;
export const BADGE_NEUTRAL = `${BADGE_BASE} border-slate-300 bg-slate-100 text-slate-700 dark:border-zinc-700 dark:bg-obsidian-elevated dark:text-zinc-300`;

export const DOT_BASE = 'h-[7px] w-[7px] shrink-0 rounded-full';
export const DOT_EMERALD = `${DOT_BASE} bg-emerald-500 animate-pulse`;
export const DOT_AMBER = `${DOT_BASE} bg-amber-500 animate-pulse`;
export const DOT_TEAL = `${DOT_BASE} bg-teal-400 animate-pulse`;
export const DOT_ROSE = `${DOT_BASE} bg-rose-600`;

export const CARD_SURFACE =
	'min-w-0 max-w-full shrink-0 overflow-hidden rounded-[10px] border border-slate-200 bg-white dark:border-zinc-800 dark:bg-obsidian-surface';

export const KV_ROW =
	'flex min-w-0 max-w-full flex-wrap items-center justify-between gap-x-2 gap-y-1 rounded-md border border-slate-200 bg-slate-50 px-2 py-1.5 text-xs max-[520px]:flex-col max-[520px]:items-start dark:border-zinc-800 dark:bg-obsidian-canvas';

export const FIELD_LABEL =
	'mb-1 block text-[11px] font-semibold text-slate-600 dark:text-zinc-400';

export const HINT_TEXT = 'text-[11px] text-slate-500 dark:text-zinc-500';

export const SECTION_HDR =
	'flex shrink-0 flex-wrap items-center justify-between gap-x-2 gap-y-1.5';

export const SECTION_TITLE = 'm-0 flex items-center gap-2 text-sm font-semibold';

export const EMPTY_STATE =
	'flex flex-col items-center gap-2 rounded-[10px] border border-dashed border-slate-300 px-5 py-7 text-center text-slate-600 dark:border-zinc-700 dark:text-zinc-400';

export const SKELETON_BOX =
	'flex flex-col gap-2 rounded-[10px] border border-slate-200 bg-white p-3.5 dark:border-zinc-800 dark:bg-obsidian-surface';

export const SKELETON_LINE = 'h-3 animate-pulse rounded bg-slate-100 dark:bg-obsidian-elevated';

export const DIALOG_BASE =
	'm-auto max-h-[calc(100dvh-24px)] w-[min(520px,calc(100vw-24px))] overflow-y-auto rounded-[10px] border border-slate-300 bg-white p-0 text-slate-900 shadow-[0_4px_16px_rgba(15,23,42,0.08)] dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-100 dark:shadow-[0_8px_24px_rgba(0,0,0,0.45)]';

export const DIALOG_WIDE =
	'm-auto max-h-[calc(100dvh-24px)] w-[min(640px,calc(100vw-24px))] overflow-y-auto rounded-[10px] border border-slate-300 bg-white p-0 text-slate-900 shadow-[0_4px_16px_rgba(15,23,42,0.08)] dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-100 dark:shadow-[0_8px_24px_rgba(0,0,0,0.45)]';

export const DLG_HDR =
	'flex items-center justify-between gap-2 border-b border-slate-200 px-4 py-3 text-sm font-semibold dark:border-zinc-800';

export const DLG_BODY = 'flex flex-col gap-2.5 px-4 py-3.5';

export const DLG_FTR =
	'flex flex-wrap items-center justify-end gap-2 border-t border-slate-200 bg-slate-50 px-4 py-2.5 dark:border-zinc-800 dark:bg-obsidian-canvas';

export const FORM_ERROR =
	'rounded-md border border-rose-600/40 bg-rose-600/16 px-2.5 py-[7px] text-xs text-rose-800 dark:text-rose-400';

export const KBD_KEY =
	'rounded border border-slate-300 bg-slate-100 px-1 py-px font-mono text-[10px] text-slate-700 dark:border-zinc-700 dark:bg-obsidian-elevated dark:text-zinc-300';
