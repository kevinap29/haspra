import { LiveHaspraClient } from '../api/client';
import { NotificationStore } from './notifications.svelte';
import type {
	ActiveProcessDto,
	ApprovalDecisionAction,
	ApprovalHeartbeatEvent,
	ApprovalResolvedEvent,
	AuditEntryDto,
	AutoApproveMode,
	BootstrapStateDto,
	GeminiSkillTemplateDto,
	HostInfoDto,
	OAuthRevealData,
	PendingApprovalDto,
	RevokeConfirmRequest,
	SdlcBundleStatusDto,
	SessionRuleDto,
	SseEventType,
	SystemModeDto,
	TokenRevealData,
	TokenStatusDto,
	WorkspaceDto,
	WorkspaceUpsertRequest
} from '../types/admin';

export type AdminTab = 'console' | 'workspaces';
export type ThemeMode = 'dark' | 'light';
export type ToastTone = 'ok' | 'warn' | 'error';
export type SseConnectionState = 'connecting' | 'connected' | 'reconnecting' | 'disconnected';

export interface ToastItem {
	id: number;
	message: string;
	tone: ToastTone;
}

export interface ApprovalDraft {
	scope?: string;
	reason?: string;
}

export class AdminConsoleStore {
	activeTab = $state<AdminTab>('console');
	theme = $state<ThemeMode>('dark');
	state = $state<BootstrapStateDto | null>(null);
	sseState = $state<SseConnectionState>('connecting');
	csrfExpiredMessage = $state<string | null>(null);
	nowMs = $state<number>(Date.now());

	activeFileIndexByApproval = $state<Record<string, number>>({});
	approvalDrafts = $state<Record<string, ApprovalDraft>>({});
	expandedAuditIds = $state<Record<string, boolean>>({});
	auditSearch = $state('');
	auditFilter = $state('ALL');
	auditAutoScroll = $state(true);
	auditClearedAtMs = $state(0);

	sessionDrawerOpen = $state(false);
	confirmRemoveAlias = $state<string | null>(null);

	workspaceModalOpen = $state(false);
	editingWorkspace = $state<WorkspaceDto | null>(null);
	sdlcModalOpen = $state(false);
	revokeModal = $state<RevokeConfirmRequest | null>(null);
	oauthReveal = $state<OAuthRevealData | null>(null);
	tokenReveal = $state<TokenRevealData | null>(null);
	geminiSkillModalOpen = $state(false);
	geminiSkillLoading = $state(false);
	geminiSkillHighlightOnOpen = false;
	geminiSkillTemplate = $state<GeminiSkillTemplateDto | null>(null);

	busyActions = $state<Record<string, boolean>>({});
	toasts = $state<ToastItem[]>([]);

	readonly notifications: NotificationStore;
	client: LiveHaspraClient;

	private nextToastId = 1;
	private toastTimers: Record<number, ReturnType<typeof setTimeout>> = Object.create(null);
	private unsubscribeSse: (() => void) | null = null;
	private tickTimer: ReturnType<typeof setInterval> | null = null;
	private skillFetchPromise: Promise<GeminiSkillTemplateDto> | null = null;

	constructor() {
		this.client = new LiveHaspraClient('', {
			onCsrfInvalid: (msg) => this.markCsrfExpired(msg)
		});
		this.notifications = new NotificationStore(
			(msg, tone) => this.toast(msg, tone),
			() => this.switchTab('console')
		);
	}

	get pendingCount(): number {
		return this.state?.pendingApprovals?.length ?? 0;
	}

	get activeProcessCount(): number {
		return this.state?.activeProcesses?.length ?? 0;
	}

	get documentTitle(): string {
		if (this.state?.mode?.isPaused) return 'PAUSED \u2014 Haspra';
		if (this.pendingCount > 0) return `(${this.pendingCount}) Pending \u2014 Haspra`;
		return 'Haspra \u2014 Local Workspace MCP Console';
	}

	get sseStatusText(): string {
		switch (this.sseState) {
			case 'connected':
				return 'SSE Stream: Connected';
			case 'reconnecting':
				return 'SSE Stream: Reconnecting...';
			case 'disconnected':
				return 'SSE Stream: Disconnected \u2014 click Sync';
			default:
				return 'SSE Stream: Connecting...';
		}
	}

	get sseStatusClass(): string {
		switch (this.sseState) {
			case 'connected':
				return 'text-emerald-700 dark:text-emerald-400';
			case 'disconnected':
				return 'text-rose-700 dark:text-rose-400';
			default:
				return 'text-amber-700 dark:text-amber-400';
		}
	}

	init(csrfToken: string): () => void {
		this.client = new LiveHaspraClient(csrfToken, {
			onCsrfInvalid: (msg) => this.markCsrfExpired(msg)
		});
		this.loadInitialTheme();
		this.notifications.refreshInitialState();
		this.connectStream();

		this.tickTimer = setInterval(() => {
			this.nowMs = Date.now();
		}, 250);

		const onBeforeUnload = () => {
			this.dispose();
		};
		window.addEventListener('beforeunload', onBeforeUnload);

		return () => {
			window.removeEventListener('beforeunload', onBeforeUnload);
			this.dispose();
		};
	}

	dispose(): void {
		if (this.tickTimer !== null) {
			clearInterval(this.tickTimer);
			this.tickTimer = null;
		}
		if (this.unsubscribeSse) {
			this.unsubscribeSse();
			this.unsubscribeSse = null;
		}
		for (const key of Object.keys(this.toastTimers)) {
			const id = Number(key);
			clearTimeout(this.toastTimers[id]);
			delete this.toastTimers[id];
		}
		this.notifications.closeAll();
	}

	private loadInitialTheme(): void {
		let saved = 'dark';
		try {
			saved = localStorage.getItem('haspra_theme') || 'dark';
		} catch {
			/* ignore */
		}
		this.applyTheme(saved === 'light' ? 'light' : 'dark');
	}

	applyTheme(next: ThemeMode): void {
		this.theme = next;
		if (typeof document !== 'undefined') {
			document.documentElement.setAttribute('data-theme', next);
		}
		try {
			localStorage.setItem('haspra_theme', next);
		} catch {
			/* ignore */
		}
	}

	toggleTheme(): void {
		this.applyTheme(this.theme === 'dark' ? 'light' : 'dark');
	}

	switchTab(tab: AdminTab): void {
		this.activeTab = tab;
	}

	markCsrfExpired(message: string): void {
		this.csrfExpiredMessage =
			message ||
			'Haspra restarted or CSRF nonce is invalid \u2014 reload the page to renew your admin session.';
	}

	toast(message: string, tone: ToastTone = 'ok'): void {
		const id = this.nextToastId++;
		this.toasts = [...this.toasts, { id, message, tone }];
		const timer = setTimeout(() => {
			delete this.toastTimers[id];
			this.toasts = this.toasts.filter((t) => t.id !== id);
		}, 4000);
		this.toastTimers[id] = timer;
	}

	async copyText(
		text: string,
		sourceInput?: HTMLInputElement | HTMLTextAreaElement | null
	): Promise<void> {
		try {
			if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
				await navigator.clipboard.writeText(text);
				this.toast('Copied to clipboard', 'ok');
				return;
			}
		} catch {
			/* fall through to manual highlight notice */
		}
		if (sourceInput && typeof sourceInput.select === 'function') {
			sourceInput.focus();
			sourceInput.select();
		}
		this.toast('Clipboard unavailable \u2014 text highlighted, press Ctrl+C', 'warn');
	}

	isBusy(key: string): boolean {
		return Boolean(this.busyActions[key]);
	}

	async withBusy<T>(key: string, fn: () => Promise<T>): Promise<T | undefined> {
		if (this.busyActions[key]) return undefined;
		this.busyActions = { ...this.busyActions, [key]: true };
		try {
			return await fn();
		} finally {
			const next = { ...this.busyActions };
			delete next[key];
			this.busyActions = next;
		}
	}

	connectStream(): void {
		if (this.unsubscribeSse) {
			this.unsubscribeSse();
			this.unsubscribeSse = null;
		}
		this.sseState = 'connecting';
		this.unsubscribeSse = this.client.subscribe((eventType, payload) => {
			this.handleSseEvent(eventType, payload);
		});
	}

	ensureStreamConnected(): void {
		const closedState =
			typeof EventSource !== 'undefined' && typeof EventSource.CLOSED === 'number'
				? EventSource.CLOSED
				: 2;
		if (!this.client.eventSource || this.client.eventSource.readyState === closedState) {
			this.connectStream();
		}
	}

	async syncSnapshot(): Promise<void> {
		await this.withBusy('sync-snapshot', async () => {
			try {
				const snapshot = await this.client.getState();
				this.applySnapshot(snapshot);
				this.ensureStreamConnected();
				this.toast('State synchronized', 'ok');
			} catch (err) {
				const msg = err instanceof Error ? err.message : 'Failed to synchronize state';
				this.toast(msg, 'error');
			}
		});
	}

	async setAutoApprove(mode: AutoApproveMode): Promise<void> {
		await this.withBusy('auto-approve', async () => {
			try {
				const res = await this.client.setAutoApprove(mode);
				if (res && this.state) {
					this.state = { ...this.state, mode: res };
				}
				this.toast(`Auto-Approve set to ${mode.toUpperCase()}`, mode === 'off' ? 'ok' : 'warn');
			} catch (err) {
				const msg = err instanceof Error ? err.message : 'Failed to change Auto-Approve mode';
				this.toast(msg, 'error');
			}
		});
	}

	async togglePause(forceValue?: boolean): Promise<void> {
		if (!this.state?.mode) return;
		const next = forceValue !== undefined ? forceValue : !this.state.mode.isPaused;
		await this.withBusy('pause', async () => {
			try {
				await this.client.setPaused(next);
				if (this.state) {
					this.state = { ...this.state, mode: { ...this.state.mode, isPaused: next } };
				}
				this.toast(next ? 'All MCP calls PAUSED' : 'MCP calls resumed', next ? 'warn' : 'ok');
			} catch (err) {
				const msg = err instanceof Error ? err.message : 'Failed to toggle pause';
				this.toast(msg, 'error');
			}
		});
	}

	async dismissLoopBreaker(): Promise<void> {
		await this.withBusy('dismiss-lb', async () => {
			try {
				const res = await this.client.dismissLoopBreaker();
				if (res && this.state) {
					this.state = { ...this.state, mode: res };
				}
				this.toast('Loop Breaker alert dismissed', 'ok');
			} catch (err) {
				const msg = err instanceof Error ? err.message : 'Failed to dismiss Loop Breaker alert';
				this.toast(msg, 'error');
			}
		});
	}

	setActiveFileIndex(approvalId: string, idx: number): void {
		this.activeFileIndexByApproval = { ...this.activeFileIndexByApproval, [approvalId]: idx };
	}

	setApprovalDraft(approvalId: string, patch: ApprovalDraft): void {
		const prev = this.approvalDrafts[approvalId] ?? {};
		this.approvalDrafts = { ...this.approvalDrafts, [approvalId]: { ...prev, ...patch } };
	}

	async resolveApproval(
		id: string,
		decision: ApprovalDecisionAction,
		sessionScope: string | null = null,
		reason = ''
	): Promise<void> {
		await this.withBusy(`resolve:${id}`, async () => {
			try {
				await this.client.resolveApproval(id, { decision, sessionScope, reason });
				const nextDrafts = { ...this.approvalDrafts };
				delete nextDrafts[id];
				this.approvalDrafts = nextDrafts;
				this.toast(
					decision === 'reject'
						? 'Request rejected'
						: decision === 'session'
							? 'Approved and session rule created'
							: 'Approved once',
					decision === 'reject' ? 'warn' : 'ok'
				);
			} catch (err) {
				const msg = err instanceof Error ? err.message : 'Failed to resolve approval';
				this.toast(msg, 'error');
			}
		});
	}

	async killProcess(pid: number): Promise<void> {
		await this.withBusy(`kill:${pid}`, async () => {
			try {
				await this.client.killProcess(pid);
				this.toast(`Process PID ${pid} killed`, 'warn');
			} catch (err) {
				const msg = err instanceof Error ? err.message : 'Failed to kill process';
				this.toast(msg, 'error');
			}
		});
	}

	toggleAuditExpanded(id: string): void {
		const next = { ...this.expandedAuditIds };
		if (next[id]) {
			delete next[id];
		} else {
			next[id] = true;
		}
		this.expandedAuditIds = next;
	}

	async exportAuditJsonl(): Promise<void> {
		try {
			await this.client.exportAuditJsonl();
			this.toast('Exported audit log (.jsonl)', 'ok');
		} catch (err) {
			const msg = err instanceof Error ? err.message : 'Failed to export audit log';
			this.toast(msg, 'error');
		}
	}

	clearAuditView(): void {
		this.auditClearedAtMs = Date.now();
		this.toast('Audit terminal view cleared (server history preserved)', 'ok');
	}

	async deleteSessionRule(id: string): Promise<void> {
		await this.withBusy(`del-rule:${id}`, async () => {
			try {
				await this.client.deleteSessionRule(id);
				if (this.state) {
					this.state = {
						...this.state,
						sessionRules: (this.state.sessionRules ?? []).filter((r) => r.id !== id)
					};
				}
				this.toast('Session rule removed', 'ok');
			} catch (err) {
				const msg = err instanceof Error ? err.message : 'Failed to remove session rule';
				this.toast(msg, 'error');
			}
		});
	}

	async resetSessionRules(): Promise<void> {
		await this.withBusy('reset-rules', async () => {
			try {
				await this.client.resetSessionRules();
				if (this.state) {
					this.state = { ...this.state, sessionRules: [] };
				}
				this.toast('All session rules cleared', 'warn');
			} catch (err) {
				const msg = err instanceof Error ? err.message : 'Failed to clear session rules';
				this.toast(msg, 'error');
			}
		});
	}

	/* Tab 2: Workspaces & SDLC Bundle */
	openWorkspaceModal(ws: WorkspaceDto | null): void {
		this.editingWorkspace = ws;
		this.workspaceModalOpen = true;
	}

	closeWorkspaceModal(): void {
		this.workspaceModalOpen = false;
		this.editingWorkspace = null;
	}

	async updateWorkspacePatch(
		alias: string,
		patch: Partial<WorkspaceUpsertRequest>
	): Promise<boolean> {
		const res = await this.withBusy(`ws:${alias}`, async (): Promise<boolean> => {
			const ws = (this.state?.workspaces ?? []).find((w) => w.alias === alias);
			if (!ws) return false;
			const fullDto: WorkspaceUpsertRequest = {
				rootPath: ws.rootPath,
				enabled: ws.enabled,
				policy: ws.policy,
				autoApproveOverride: ws.autoApproveOverride,
				protectedBranches: Array.isArray(ws.protectedBranches) ? ws.protectedBranches : [],
				...patch
			};
			try {
				await this.client.updateWorkspace(alias, fullDto);
				this.toast(`Workspace "${alias}" updated`, 'ok');
				return true;
			} catch (err) {
				const msg = err instanceof Error ? err.message : 'Failed to update workspace';
				this.toast(msg, 'error');
				if (this.state) {
					this.state = { ...this.state, workspaces: [...this.state.workspaces] };
				}
				return false;
			}
		});
		return res === true;
	}

	async saveWorkspace(dto: WorkspaceUpsertRequest): Promise<string | null> {
		try {
			if (this.editingWorkspace) {
				const targetAlias = this.editingWorkspace.alias;
				await this.client.updateWorkspace(targetAlias, dto);
				this.toast(`Workspace "${targetAlias}" saved`, 'ok');
			} else {
				await this.client.createWorkspace(dto);
				this.toast(`Workspace "${dto.alias ?? ''}" added`, 'ok');
			}
			this.closeWorkspaceModal();
			return null;
		} catch (err) {
			return err instanceof Error ? err.message : 'Validation failed';
		}
	}

	async deleteWorkspace(alias: string): Promise<void> {
		await this.withBusy(`ws:${alias}`, async () => {
			try {
				await this.client.deleteWorkspace(alias);
				this.confirmRemoveAlias = null;
				this.toast(`Workspace "${alias}" removed`, 'warn');
			} catch (err) {
				const msg = err instanceof Error ? err.message : 'Failed to remove workspace';
				this.toast(msg, 'error');
			}
		});
	}

	openSdlcModal(): void {
		this.sdlcModalOpen = true;
	}

	closeSdlcModal(): void {
		this.sdlcModalOpen = false;
	}

	option1aBannerDismissed = $state(false);

	validateSdlcBundle(path: string): Promise<SdlcBundleStatusDto> {
		return this.client.validateSdlcBundle(path);
	}

	async saveSdlcBundle(
		path: string,
		useBuiltInSdlcPack?: boolean | null
	): Promise<string | null> {
		try {
			const res = await this.client.updateSdlcBundle(path, useBuiltInSdlcPack);
			if (this.state?.host) {
				this.state = {
					...this.state,
					host: {
						...this.state.host,
						sdlcBundlePath: res.normalizedStoredPath || null,
						sdlcGuardrailStatus: res.status || 'Unknown',
						useBuiltInSdlcPack:
							res.useBuiltInSdlcPack !== undefined
								? res.useBuiltInSdlcPack
								: this.state.host.useBuiltInSdlcPack
					}
				};
			}
			this.closeSdlcModal();
			if (res.warning) {
				this.toast(res.warning, 'warn');
			} else {
				const msg =
					res.status === 'BuiltIn'
						? 'Built-in Embedded SDLC Pack enabled live (Zero Node.js)'
						: res.normalizedStoredPath
							? `SDLC bundle updated & applied live (${res.status})`
							: 'SDLC bundle cleared (SilentSkip)';
				this.toast(msg, 'ok');
			}
			return null;
		} catch (err) {
			return err instanceof Error ? err.message : 'Failed to save SDLC bundle path';
		}
	}

	async enableBuiltInSdlcPack(): Promise<void> {
		await this.withBusy('sdlc-bundle', async () => {
			const err = await this.saveSdlcBundle('', true);
			if (err) {
				this.toast(err, 'error');
			} else {
				this.option1aBannerDismissed = true;
			}
		});
	}

	async keepSilentSkipSdlc(): Promise<void> {
		await this.withBusy('sdlc-bundle', async () => {
			const err = await this.saveSdlcBundle('', false);
			if (err) {
				this.toast(err, 'error');
			} else {
				this.option1aBannerDismissed = true;
			}
		});
	}

	async refreshTelemetry(days = 30): Promise<void> {
		await this.withBusy('telemetry', async () => {
			try {
				const telemetry = await this.client.getTelemetry(days);
				if (this.state) {
					this.state = { ...this.state, telemetry };
				}
			} catch (err) {
				this.toast(
					err instanceof Error ? err.message : 'Failed to refresh token telemetry',
					'error'
				);
			}
		});
	}

	/* Tab 2: Credentials, Rotation & Gemini Web Skill */
	async rotateOAuthSecretGrace(): Promise<void> {
		await this.withBusy('oauth-rotate-grace', async () => {
			try {
				const res = await this.client.rotateOAuthSecret('grace_10m');
				this.oauthReveal = {
					mcpEndpointUrl: res.mcpEndpointUrl || '',
					clientId: res.clientId || '',
					plaintextClientSecret: res.plaintextClientSecret || ''
				};
				this.toast('OAuth client secret rotated (10m grace period)', 'ok');
			} catch (err) {
				const msg = err instanceof Error ? err.message : 'Failed to rotate OAuth client secret';
				this.toast(msg, 'error');
			}
		});
	}

	async revokePreviousOAuthSecret(): Promise<void> {
		await this.withBusy('oauth-revoke-prev', async () => {
			try {
				await this.client.revokePreviousOAuthSecret();
				this.toast('Previous OAuth secret revoked immediately', 'warn');
			} catch (err) {
				const msg =
					err instanceof Error ? err.message : 'Failed to revoke previous OAuth secret';
				this.toast(msg, 'error');
			}
		});
	}

	async rotateTokenGrace(): Promise<void> {
		await this.withBusy('token-rotate-grace', async () => {
			try {
				const res = await this.client.rotateToken('grace_10m');
				const tok = res.plaintextToken || '';
				this.tokenReveal = {
					plaintextToken: tok,
					headerSnippet: `Authorization: Bearer ${tok}`
				};
				this.toast('Static PAT rotated (10m grace period)', 'ok');
			} catch (err) {
				const msg = err instanceof Error ? err.message : 'Failed to rotate Static PAT';
				this.toast(msg, 'error');
			}
		});
	}

	async revokePreviousToken(): Promise<void> {
		await this.withBusy('token-revoke-prev', async () => {
			try {
				await this.client.revokePreviousToken();
				this.toast('Previous Static PAT revoked immediately', 'warn');
			} catch (err) {
				const msg = err instanceof Error ? err.message : 'Failed to revoke previous Static PAT';
				this.toast(msg, 'error');
			}
		});
	}

	openRevokeConfirm(req: RevokeConfirmRequest): void {
		this.revokeModal = req;
	}

	closeRevokeConfirm(): void {
		this.revokeModal = null;
	}

	async confirmRevoke(): Promise<void> {
		const req = this.revokeModal;
		if (!req) return;
		this.revokeModal = null;
		await this.withBusy('revoke-confirm', async () => {
			try {
				if (req.action === 'oauth_secret_now') {
					const res = await this.client.rotateOAuthSecret('revoke_now');
					this.oauthReveal = {
						mcpEndpointUrl: res.mcpEndpointUrl || '',
						clientId: res.clientId || '',
						plaintextClientSecret: res.plaintextClientSecret || ''
					};
					this.toast('OAuth client secret revoked & rotated immediately', 'warn');
				} else if (req.action === 'oauth_sessions') {
					await this.client.revokeOAuthSessions();
					this.toast('All OAuth sessions revoked', 'warn');
				} else if (req.action === 'pat_now') {
					const res = await this.client.rotateToken('revoke_now');
					const tok = res.plaintextToken || '';
					this.tokenReveal = {
						plaintextToken: tok,
						headerSnippet: `Authorization: Bearer ${tok}`
					};
					this.toast('Static PAT revoked & rotated immediately', 'warn');
				}
			} catch (err) {
				const msg = err instanceof Error ? err.message : 'Revocation action failed';
				this.toast(msg, 'error');
			}
		});
	}

	closeOAuthReveal(): void {
		this.oauthReveal = null;
	}

	closeTokenReveal(): void {
		this.tokenReveal = null;
	}

	private async loadGeminiSkillTemplate(): Promise<GeminiSkillTemplateDto> {
		if (this.geminiSkillTemplate?.markdown?.trim()) {
			return this.geminiSkillTemplate;
		}
		if (!this.skillFetchPromise) {
			this.skillFetchPromise = this.client
				.getGeminiSkillTemplate()
				.then((res) => {
					if (!res || typeof res.markdown !== 'string' || !res.markdown.trim()) {
						throw new Error('Skill template response was empty.');
					}
					this.geminiSkillTemplate = res;
					return res;
				})
				.finally(() => {
					this.skillFetchPromise = null;
				});
		}
		return this.skillFetchPromise;
	}

	async copyGeminiSkillDirect(): Promise<void> {
		await this.withBusy('copy-gemini-skill', async () => {
			try {
				const res = await this.loadGeminiSkillTemplate();
				if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
					try {
						await navigator.clipboard.writeText(res.markdown);
						this.toast('Gemini Web skill template copied to clipboard', 'ok');
						return;
					} catch {
						/* fall through to modal highlight fallback */
					}
				}
				this.geminiSkillHighlightOnOpen = true;
				this.geminiSkillModalOpen = true;
				this.toast('Clipboard unavailable \u2014 template highlighted, press Ctrl+C', 'warn');
			} catch (err) {
				const msg =
					err instanceof Error ? err.message : 'Failed to load Gemini Web skill template';
				this.toast(msg, 'error');
			}
		});
	}

	async previewGeminiSkill(): Promise<void> {
		await this.withBusy('preview-gemini-skill', async () => {
			this.geminiSkillLoading = !this.geminiSkillTemplate;
			this.geminiSkillModalOpen = true;
			try {
				await this.loadGeminiSkillTemplate();
			} catch (err) {
				this.geminiSkillModalOpen = false;
				const msg =
					err instanceof Error ? err.message : 'Failed to load Gemini Web skill template';
				this.toast(msg, 'error');
			} finally {
				this.geminiSkillLoading = false;
			}
		});
	}

	closeGeminiSkillModal(): void {
		this.geminiSkillModalOpen = false;
		this.geminiSkillHighlightOnOpen = false;
	}

	private pruneApprovalMaps(activeList: readonly PendingApprovalDto[] | null | undefined): void {
		const activeIds: Record<string, true> = Object.create(null);
		for (const item of activeList ?? []) {
			if (item?.id) activeIds[item.id] = true;
		}
		const nextDrafts: Record<string, ApprovalDraft> = {};
		for (const key of Object.keys(this.approvalDrafts)) {
			if (activeIds[key]) nextDrafts[key] = this.approvalDrafts[key];
		}
		this.approvalDrafts = nextDrafts;

		const nextFileIdx: Record<string, number> = {};
		for (const key of Object.keys(this.activeFileIndexByApproval)) {
			if (activeIds[key]) nextFileIdx[key] = this.activeFileIndexByApproval[key];
		}
		this.activeFileIndexByApproval = nextFileIdx;
	}

	private dedupeAuditLogs(logs: readonly AuditEntryDto[] | null | undefined): AuditEntryDto[] {
		if (!Array.isArray(logs) || logs.length === 0) return [];
		const seen: Record<string, true> = Object.create(null);
		const deduped: AuditEntryDto[] = [];
		for (const entry of logs) {
			if (!entry || typeof entry !== 'object') continue;
			if (entry.id) {
				if (seen[entry.id]) continue;
				seen[entry.id] = true;
			}
			deduped.push(entry);
			if (deduped.length >= 200) break;
		}
		return deduped;
	}

	private applySnapshot(snapshot: BootstrapStateDto): void {
		if (!snapshot || typeof snapshot !== 'object') return;
		this.state = {
			...snapshot,
			auditLogs: this.dedupeAuditLogs(snapshot.auditLogs)
		};
		this.pruneApprovalMaps(snapshot.pendingApprovals);
		this.notifications.syncWithSnapshot(snapshot.pendingApprovals);
		this.sseState = 'connected';
	}

	private handleSseEvent(eventType: SseEventType, payload: unknown): void {
		if (eventType === '_stream_open') {
			this.sseState = 'connected';
			return;
		}
		if (eventType === '_stream_closed') {
			this.sseState = 'disconnected';
			return;
		}
		if (eventType === '_stream_error') {
			this.sseState = 'reconnecting';
			return;
		}
		if (eventType === 'snapshot') {
			this.applySnapshot(payload as BootstrapStateDto);
			return;
		}
		if (!this.state) return;

		switch (eventType) {
			case 'pending_approval': {
				const item = payload as PendingApprovalDto;
				const current = this.state.pendingApprovals ?? [];
				const idx = current.findIndex((a) => a.id === item.id);
				const updated =
					idx >= 0 ? current.map((a, i) => (i === idx ? item : a)) : [...current, item];
				this.state = { ...this.state, pendingApprovals: updated };
				this.notifications.notifyIfNew(item);
				break;
			}
			case 'approval_heartbeat': {
				const hb = payload as ApprovalHeartbeatEvent;
				if (!hb?.id) return;
				const updated = (this.state.pendingApprovals ?? []).map((a) =>
					a.id === hb.id ? { ...a, lastHeartbeatUtc: hb.lastHeartbeatUtc } : a
				);
				this.state = { ...this.state, pendingApprovals: updated };
				break;
			}
			case 'approval_resolved': {
				const res = payload as ApprovalResolvedEvent;
				const updated = (this.state.pendingApprovals ?? []).filter((a) => a.id !== res.id);
				this.state = { ...this.state, pendingApprovals: updated };

				if (res?.id) {
					const nextFileIdx = { ...this.activeFileIndexByApproval };
					delete nextFileIdx[res.id];
					this.activeFileIndexByApproval = nextFileIdx;

					const nextDrafts = { ...this.approvalDrafts };
					delete nextDrafts[res.id];
					this.approvalDrafts = nextDrafts;

					this.notifications.closeForApproval(res.id);
				}

				if (res.decision === 'timeout') {
					this.toast('Approval request timed out (Auto-Rejected)', 'warn');
				} else if (res.decision === 'cancelled') {
					this.toast('Approval request cancelled (client disconnected)', 'warn');
				}
				break;
			}
			case 'process_state': {
				const proc = payload as ActiveProcessDto;
				const current = this.state.activeProcesses ?? [];
				let updated: ActiveProcessDto[];
				if (proc.status === 'running') {
					const idx = current.findIndex((p) => p.pid === proc.pid);
					updated =
						idx >= 0 ? current.map((p, i) => (i === idx ? proc : p)) : [...current, proc];
				} else {
					updated = current.filter((p) => p.pid !== proc.pid);
				}
				this.state = { ...this.state, activeProcesses: updated };
				break;
			}
			case 'audit_entry': {
				const entry = payload as AuditEntryDto;
				if (!entry || typeof entry !== 'object') return;
				const existing = this.state.auditLogs ?? [];
				const isDuplicate = Boolean(entry.id && existing.some((e) => e.id === entry.id));
				const filtered = entry.id ? existing.filter((e) => e.id !== entry.id) : existing;
				const nextLogs = [entry, ...filtered].slice(0, 200);
				let nextTelemetry = this.state.telemetry ?? null;
				if (!isDuplicate && nextTelemetry) {
					const ret = Math.max(0, entry.details?.outputBytes ?? 0);
					const isSpillRead = Boolean(entry.details?.isSpillRead);
					const prevSpillReadBytes = nextTelemetry.spillReadBytes ?? 0;
					const prevSpillReadCalls = nextTelemetry.spillReadCalls ?? 0;
					const prevGross =
						nextTelemetry.grossSavedBytes ??
						Math.max(
							0,
							nextTelemetry.totalRawBytes -
								Math.max(0, nextTelemetry.totalReturnedBytes - prevSpillReadBytes)
						);

					if (isSpillRead) {
						const totalRaw = nextTelemetry.totalRawBytes;
						const totalReturned = nextTelemetry.totalReturnedBytes + ret;
						const nextSpillReadBytes = prevSpillReadBytes + ret;
						const saved = Math.max(0, prevGross - nextSpillReadBytes);
						const pct = totalRaw > 0 ? Math.round((saved * 1000) / totalRaw) / 10 : 0;
						nextTelemetry = {
							...nextTelemetry,
							totalCalls: nextTelemetry.totalCalls + 1,
							budgetedCalls: nextTelemetry.budgetedCalls + (ret > 0 ? 1 : 0),
							totalReturnedBytes: totalReturned,
							savedBytes: saved,
							savingsPercent: pct,
							estimatedTokensSaved: Math.floor(saved / 4),
							grossSavedBytes: prevGross,
							spillReadBytes: nextSpillReadBytes,
							spillReadCalls: prevSpillReadCalls + 1
						};
					} else {
						const raw = Math.max(ret, entry.details?.rawBytes ?? ret);
						const hasSpill = Boolean(entry.details?.spillId);
						const totalRaw = nextTelemetry.totalRawBytes + raw;
						const totalReturned = nextTelemetry.totalReturnedBytes + ret;
						const nextGross = prevGross + Math.max(0, raw - ret);
						const saved = Math.max(0, nextGross - prevSpillReadBytes);
						const pct = totalRaw > 0 ? Math.round((saved * 1000) / totalRaw) / 10 : 0;
						nextTelemetry = {
							...nextTelemetry,
							totalCalls: nextTelemetry.totalCalls + 1,
							budgetedCalls: nextTelemetry.budgetedCalls + (raw > 0 || ret > 0 ? 1 : 0),
							spillCount: nextTelemetry.spillCount + (hasSpill ? 1 : 0),
							totalRawBytes: totalRaw,
							totalReturnedBytes: totalReturned,
							savedBytes: saved,
							savingsPercent: pct,
							estimatedTokensSaved: Math.floor(saved / 4),
							grossSavedBytes: nextGross,
							spillReadBytes: prevSpillReadBytes,
							spillReadCalls: prevSpillReadCalls
						};
					}
				}
				this.state = { ...this.state, auditLogs: nextLogs, telemetry: nextTelemetry };
				break;
			}
			case 'mode_changed': {
				this.state = { ...this.state, mode: payload as SystemModeDto };
				break;
			}
			case 'session_rules_updated': {
				const rules = Array.isArray(payload) ? (payload as SessionRuleDto[]) : [];
				this.state = { ...this.state, sessionRules: rules };
				break;
			}
			case 'workspaces_updated': {
				const workspaces = Array.isArray(payload) ? (payload as WorkspaceDto[]) : [];
				this.state = { ...this.state, workspaces };
				break;
			}
			case 'token_status_changed': {
				this.state = { ...this.state, tokenStatus: payload as TokenStatusDto };
				break;
			}
			case 'host_updated': {
				this.state = { ...this.state, host: payload as HostInfoDto };
				break;
			}
		}
	}
}
