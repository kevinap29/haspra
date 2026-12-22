import { buildApprovalNotificationBody } from '../utils/format';
import type { PendingApprovalDto } from '../types/admin';

export type NotificationPermissionState = NotificationPermission | 'unsupported';

export class NotificationStore {
	enabled = $state(false);
	permission = $state<NotificationPermissionState>('default');
	busy = $state(false);

	private notifiedIds: Record<string, true> = Object.create(null);
	private activeNotifications: Record<string, Notification> = Object.create(null);
	private onToast: (message: string, tone?: 'ok' | 'warn' | 'error') => void;
	private onOpenConsole: () => void;

	constructor(
		onToast: (message: string, tone?: 'ok' | 'warn' | 'error') => void,
		onOpenConsole: () => void
	) {
		this.onToast = onToast;
		this.onOpenConsole = onOpenConsole;
		this.refreshInitialState();
	}

	private getAdminHost(): string {
		if (typeof window !== 'undefined' && window.location?.host) {
			return window.location.host;
		}
		return '127.0.0.1:5101';
	}

	refreshInitialState(): void {
		if (typeof Notification === 'undefined') {
			this.permission = 'unsupported';
			this.enabled = false;
			return;
		}
		this.permission = Notification.permission;
		const granted = Notification.permission === 'granted';
		let saved: string | null = null;
		try {
			saved = localStorage.getItem('haspra_notify_enabled');
		} catch {
			/* ignore storage errors */
		}
		if (saved === 'true') {
			this.enabled = granted;
		} else if (saved === 'false') {
			this.enabled = false;
		} else {
			this.enabled = granted;
		}
	}

	private setEnabled(next: boolean): void {
		this.enabled = Boolean(next);
		try {
			localStorage.setItem('haspra_notify_enabled', this.enabled ? 'true' : 'false');
		} catch {
			/* ignore storage errors */
		}
	}

	get buttonText(): string {
		if (this.permission === 'unsupported') return 'Alerts: N/A';
		if (this.permission === 'denied') return 'Alerts: Blocked';
		if (this.permission === 'granted' && this.enabled) return 'Alerts: ON';
		return 'Alerts: OFF';
	}

	get buttonTitle(): string {
		if (this.permission === 'unsupported') {
			return 'Desktop notifications are not supported by this browser';
		}
		if (this.permission === 'denied') {
			return `Notifications are blocked \u2014 allow notifications for ${this.getAdminHost()} in browser site settings`;
		}
		if (this.permission === 'granted' && this.enabled) {
			return 'Desktop approval alerts are ON (fires when tab is unfocused). Click to disable.';
		}
		return this.permission === 'granted'
			? 'Desktop approval alerts are OFF. Click to enable.'
			: 'Click to enable Desktop approval alerts';
	}

	get isActive(): boolean {
		return this.permission === 'granted' && this.enabled;
	}

	async toggle(): Promise<void> {
		if (typeof Notification === 'undefined') {
			this.permission = 'unsupported';
			return;
		}
		this.permission = Notification.permission;
		if (this.permission === 'denied') {
			this.onToast(
				`Browser blocked notifications \u2014 enable them for ${this.getAdminHost()} in site settings`,
				'warn'
			);
			return;
		}
		if (this.permission === 'granted') {
			const next = !this.enabled;
			this.setEnabled(next);
			this.onToast(
				next ? 'Desktop approval alerts enabled' : 'Desktop approval alerts disabled',
				'ok'
			);
			return;
		}
		if (this.busy) return;
		this.busy = true;
		try {
			const result = await Notification.requestPermission();
			this.permission = result;
			if (result === 'granted') {
				this.setEnabled(true);
				this.onToast('Desktop approval alerts enabled', 'ok');
			} else {
				this.setEnabled(false);
				this.onToast('Desktop notifications blocked by browser', 'warn');
			}
		} catch {
			this.setEnabled(false);
			this.onToast('Desktop notifications blocked by browser', 'warn');
		} finally {
			this.busy = false;
		}
	}

	syncWithSnapshot(pendingList: readonly PendingApprovalDto[] | null | undefined): void {
		const list = Array.isArray(pendingList) ? pendingList : [];
		const currentIds: Record<string, true> = Object.create(null);
		for (const item of list) {
			if (item?.id) {
				currentIds[item.id] = true;
				this.notifiedIds[item.id] = true;
			}
		}
		for (const id of Object.keys(this.activeNotifications)) {
			if (!currentIds[id]) {
				const notif = this.activeNotifications[id];
				delete this.activeNotifications[id];
				try {
					notif.close();
				} catch {
					/* ignore */
				}
			}
		}
		for (const id of Object.keys(this.notifiedIds)) {
			if (!currentIds[id]) {
				delete this.notifiedIds[id];
			}
		}
	}

	notifyIfNew(item: PendingApprovalDto): void {
		if (!item?.id || this.notifiedIds[item.id]) return;
		this.notifiedIds[item.id] = true;
		if (typeof Notification === 'undefined') return;
		if (Notification.permission !== 'granted' || !this.enabled) return;
		const isUnfocused =
			Boolean(document.hidden) ||
			(typeof document.hasFocus === 'function' && !document.hasFocus());
		if (!isUnfocused) return;

		const title = `Haspra Approval Required (${item.tool || 'tool'})`;
		const body = buildApprovalNotificationBody(item);
		try {
			const notif = new Notification(title, {
				body,
				tag: `haspra-approval-${item.id}`,
				requireInteraction: true
			});
			this.activeNotifications[item.id] = notif;
			notif.onclick = () => {
				try {
					window.focus();
				} catch {
					/* ignore */
				}
				this.onOpenConsole();
				try {
					notif.close();
				} catch {
					/* ignore */
				}
			};
			notif.onclose = () => {
				if (this.activeNotifications[item.id] === notif) {
					delete this.activeNotifications[item.id];
				}
			};
		} catch {
			/* ignore browser notification errors */
		}
	}

	closeForApproval(id: string | null | undefined): void {
		if (!id) return;
		delete this.notifiedIds[id];
		const existing = this.activeNotifications[id];
		if (existing) {
			delete this.activeNotifications[id];
			try {
				existing.close();
			} catch {
				/* ignore */
			}
		}
	}

	closeAll(): void {
		for (const id of Object.keys(this.activeNotifications)) {
			const notif = this.activeNotifications[id];
			delete this.activeNotifications[id];
			try {
				notif.close();
			} catch {
				/* ignore */
			}
		}
	}
}
