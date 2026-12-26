import type {
	EditDiffLineDto,
	OAuthApprovalPayloadDto,
	OAuthTokenStatusDto,
	PendingApprovalDto,
	TokenStatusDto
} from '../types/admin';

export function formatTimeShort(iso: string | null | undefined): string {
	if (!iso) return '-';
	const d = new Date(iso);
	if (Number.isNaN(d.getTime())) return '-';
	const pad = (n: number) => String(n).padStart(2, '0');
	return `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}.${String(d.getMilliseconds()).padStart(3, '0')}`;
}

export function formatDateTime(iso: string | null | undefined): string {
	if (!iso) return 'Never';
	const d = new Date(iso);
	if (Number.isNaN(d.getTime())) return 'Never';
	return `${d.toISOString().replace('T', ' ').slice(0, 19)} UTC`;
}

export function formatCountdown(ms: number): string {
	const clamped = Math.max(0, Math.ceil(ms / 1000));
	const m = Math.floor(clamped / 60);
	const s = clamped % 60;
	return `${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`;
}

export function formatRemainingTtl(
	expiresIso: string | null | undefined,
	nowMs: number
): string | null {
	if (!expiresIso) return null;
	const targetMs = new Date(expiresIso).getTime();
	if (Number.isNaN(targetMs)) return null;
	const remainingMs = targetMs - nowMs;
	if (remainingMs <= 0) return 'Expiring';
	const totalSec = Math.ceil(remainingMs / 1000);
	if (totalSec < 60) return `${totalSec}s left`;
	const totalMin = Math.floor(totalSec / 60);
	if (totalMin < 60) {
		const remSec = totalSec % 60;
		return `${totalMin}m ${String(remSec).padStart(2, '0')}s`;
	}
	const h = Math.floor(totalMin / 60);
	const remMin = totalMin % 60;
	return `${h}h ${String(remMin).padStart(2, '0')}m`;
}

export function formatElapsed(ms: number): string {
	const sec = Math.max(0, ms / 1000);
	const m = Math.floor(sec / 60);
	const rem = (sec % 60).toFixed(1).padStart(4, '0');
	return `${String(m).padStart(2, '0')}:${rem}`;
}

export function formatHeartbeatText(iso: string | null | undefined): string {
	if (!iso) return 'Heartbeat sent (10s)';
	const d = new Date(iso);
	if (Number.isNaN(d.getTime())) return 'Heartbeat sent (10s)';
	const pad = (n: number) => String(n).padStart(2, '0');
	return `Heartbeat OK (${pad(d.getUTCHours())}:${pad(d.getUTCMinutes())}:${pad(d.getUTCSeconds())})`;
}

export function isValidAlias(alias: string | null | undefined): boolean {
	return /^[a-z0-9][a-z0-9-]{1,31}$/.test(alias || '');
}

export function validateRootPath(raw: string | null | undefined): string | null {
	const p = (raw || '').trim();
	if (!p) return 'Root path is required.';
	if (p.startsWith('\\\\?\\') || p.startsWith('\\\\.\\')) {
		return 'Extended device prefixes are forbidden.';
	}
	if (p.startsWith('\\\\')) return 'UNC network paths are forbidden.';
	if (/^[A-Za-z]:\\?$/.test(p) || p === '/') {
		return 'Raw drive or filesystem root cannot be registered.';
	}
	if (p.includes('..')) return 'Parent traversal segments are forbidden.';
	const afterDrive = /^[A-Za-z]:/.test(p) ? p.slice(2) : p;
	if (afterDrive.includes(':')) {
		return 'Alternate data streams or colons in path segments are forbidden.';
	}
	const lower = p.toLowerCase();
	const forbidden = ['c:\\windows', '/etc', '/proc', '/sys', '/dev', '.ssh', '.gnupg', '.aws'];
	if (forbidden.some((f) => lower === f || lower.startsWith(`${f}\\`) || lower.startsWith(`${f}/`))) {
		return 'Protected system or credential directories cannot be registered.';
	}
	if (!/^[A-Za-z]:\\/.test(p) && !p.startsWith('/')) {
		return 'Root path must be an absolute local directory path.';
	}
	return null;
}

export function canApproveForSession(item: PendingApprovalDto | null | undefined): boolean {
	return Boolean(
		item &&
			item.tool !== 'oauth_authorize' &&
			Array.isArray(item.sessionScopeOptions) &&
			item.sessionScopeOptions.length > 0
	);
}

export function formatDiffLineText(line: EditDiffLineDto | null | undefined): string {
	if (!line) return '';
	const text = line.text != null ? String(line.text) : '';
	if (line.type === 'hunk') return text;
	if (line.type === 'add') return `+ ${text}`;
	if (line.type === 'del') return `- ${text}`;
	return `  ${text}`;
}

export function getOAuthStatus(
	tokenStatus: TokenStatusDto | null | undefined
): OAuthTokenStatusDto | null {
	if (!tokenStatus) return null;
	return tokenStatus.oAuth || tokenStatus.oauth || null;
}

export function getOAuthPayload(
	item: PendingApprovalDto | null | undefined
): OAuthApprovalPayloadDto | null {
	if (!item) return null;
	return item.oAuthPayload || item.oauthPayload || null;
}

export function buildApprovalNotificationBody(item: PendingApprovalDto | null | undefined): string {
	if (!item) return 'Approval required';
	const workspace = item.workspace || 'workspace';
	if (item.tool === 'apply_edits') {
		const ep = item.editPayload;
		const dominantOp = ep?.dominantOp || 'EDIT';
		const fileCount = Array.isArray(ep?.files) ? ep.files.length : 0;
		return `${workspace} \u00B7 ${dominantOp} (${fileCount} file(s))`;
	}
	if (item.tool === 'run_checks') {
		const cp = item.checkPayload;
		const target = cp?.preset ? `preset:${cp.preset}` : cp?.executable || 'command';
		return `${workspace} \u00B7 ${target}`;
	}
	if (item.tool === 'oauth_authorize') {
		const oauthPayload = getOAuthPayload(item);
		return `OAuth 2.1 Connect \u00B7 ${oauthPayload?.redirectHost || 'external client'}`;
	}
	return `${workspace} \u00B7 Approval required`;
}

export function dedupeStrings(items: readonly string[] | null | undefined): string[] {
	if (!Array.isArray(items) || items.length === 0) return [];
	const seen = new Set<string>();
	const result: string[] = [];
	for (const raw of items) {
		if (typeof raw !== 'string') continue;
		const trimmed = raw.trim();
		if (!trimmed) continue;
		const key = trimmed.toLowerCase();
		if (seen.has(key)) continue;
		seen.add(key);
		result.push(trimmed);
	}
	return result;
}
