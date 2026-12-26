import type {
	ActiveProcessDto,
	ApprovalResolveRequest,
	ApprovalResolveResponse,
	AutoApproveMode,
	BootstrapStateDto,
	GeminiSkillTemplateDto,
	OAuthClientSecretRotationResult,
	OAuthSessionsRevocationResult,
	RotationMode,
	SdlcBundleStatusDto,
	SseEventType,
	StaticTokenRotationResult,
	SystemModeDto,
	TokenSavingsSummaryDto,
	TokenStatusDto,
	WorkspaceDto,
	WorkspaceUpsertRequest
} from '../types/admin';

export interface HaspraApiError extends Error {
	errorCode: string;
	validationErrors?: Record<string, string[]>;
}

export interface LiveHaspraClientOptions {
	onCsrfInvalid?: (message: string) => void;
}

const SSE_EVENTS: readonly SseEventType[] = [
	'snapshot',
	'pending_approval',
	'approval_heartbeat',
	'approval_resolved',
	'process_state',
	'audit_entry',
	'mode_changed',
	'session_rules_updated',
	'workspaces_updated',
	'token_status_changed',
	'host_updated'
];

export class LiveHaspraClient {
	readonly csrfToken: string;
	private readonly onCsrfInvalid: ((message: string) => void) | null;
	eventSource: EventSource | null = null;

	constructor(csrfToken: string, options?: LiveHaspraClientOptions) {
		this.csrfToken = csrfToken || '';
		this.onCsrfInvalid =
			options && typeof options.onCsrfInvalid === 'function' ? options.onCsrfInvalid : null;
	}

	private async request<T>(method: string, url: string, body?: unknown): Promise<T> {
		const headers: Record<string, string> = {
			'X-Haspra-Csrf': this.csrfToken
		};
		const opts: RequestInit = {
			method,
			headers,
			credentials: 'same-origin'
		};
		if (body !== undefined) {
			headers['Content-Type'] = 'application/json';
			opts.body = JSON.stringify(body);
		}

		const res = await fetch(url, opts);
		if (!res.ok) {
			let err: {
				errorCode: string;
				message: string;
				validationErrors?: Record<string, string[]>;
			} = {
				errorCode: `HTTP_${res.status}`,
				message: `Request failed with status ${res.status}`
			};
			try {
				const parsed = (await res.json()) as {
					errorCode?: string;
					message?: string;
					validationErrors?: Record<string, string[]>;
				};
				if (parsed && (parsed.message || parsed.errorCode)) {
					err = {
						errorCode: parsed.errorCode || err.errorCode,
						message: parsed.message || err.message,
						validationErrors: parsed.validationErrors
					};
				}
			} catch {
				/* keep generic error */
			}
			if (err.errorCode === 'CSRF_INVALID' && this.onCsrfInvalid) {
				this.onCsrfInvalid(err.message);
			}
			const apiErr = new Error(err.message) as HaspraApiError;
			apiErr.errorCode = err.errorCode;
			apiErr.validationErrors = err.validationErrors;
			throw apiErr;
		}

		const ct = res.headers.get('content-type') || '';
		return (ct.includes('application/json') ? res.json() : res.text()) as Promise<T>;
	}

	getState(): Promise<BootstrapStateDto> {
		return this.request<BootstrapStateDto>('GET', '/admin/api/state');
	}

	subscribe(onEvent: (eventType: SseEventType, payload: unknown) => void): () => void {
		if (this.eventSource) {
			this.eventSource.close();
		}
		const es = new EventSource('/admin/api/stream');
		for (const type of SSE_EVENTS) {
			es.addEventListener(type, (ev) => {
				try {
					onEvent(type, JSON.parse((ev as MessageEvent<string>).data));
				} catch {
					/* ignore malformed frame */
				}
			});
		}
		es.onerror = () => {
			const closedState =
				typeof EventSource !== 'undefined' && typeof EventSource.CLOSED === 'number'
					? EventSource.CLOSED
					: 2;
			if (es.readyState === closedState) {
				onEvent('_stream_closed', { connected: false, closed: true });
			} else {
				onEvent('_stream_error', { connected: false, closed: false });
			}
		};
		es.onopen = () => onEvent('_stream_open', { connected: true });
		this.eventSource = es;

		return () => {
			es.close();
			if (this.eventSource === es) {
				this.eventSource = null;
			}
		};
	}

	resolveApproval(id: string, payload: ApprovalResolveRequest): Promise<ApprovalResolveResponse> {
		return this.request<ApprovalResolveResponse>(
			'POST',
			`/admin/api/approvals/${encodeURIComponent(id)}/resolve`,
			payload
		);
	}

	deleteSessionRule(id: string): Promise<{ deleted: boolean; id: string }> {
		return this.request<{ deleted: boolean; id: string }>(
			'DELETE',
			`/admin/api/session-rules/${encodeURIComponent(id)}`
		);
	}

	resetSessionRules(): Promise<{ cleared: boolean }> {
		return this.request<{ cleared: boolean }>('DELETE', '/admin/api/session-rules');
	}

	setAutoApprove(mode: AutoApproveMode): Promise<SystemModeDto> {
		return this.request<SystemModeDto>('POST', '/admin/api/controls/auto-approve', { mode });
	}

	setPaused(paused: boolean): Promise<{ isPaused: boolean }> {
		return this.request<{ isPaused: boolean }>('POST', '/admin/api/controls/pause', {
			paused: Boolean(paused)
		});
	}

	dismissLoopBreaker(): Promise<SystemModeDto> {
		return this.request<SystemModeDto>('POST', '/admin/api/controls/loop-breaker/dismiss', {});
	}

	killProcess(pid: number): Promise<ActiveProcessDto> {
		return this.request<ActiveProcessDto>(
			'POST',
			`/admin/api/processes/${encodeURIComponent(String(pid))}/kill`,
			{}
		);
	}

	createWorkspace(dto: WorkspaceUpsertRequest): Promise<WorkspaceDto> {
		return this.request<WorkspaceDto>('POST', '/admin/api/workspaces', dto);
	}

	updateWorkspace(alias: string, dto: WorkspaceUpsertRequest): Promise<WorkspaceDto> {
		return this.request<WorkspaceDto>(
			'PUT',
			`/admin/api/workspaces/${encodeURIComponent(alias)}`,
			dto
		);
	}

	deleteWorkspace(alias: string): Promise<{ deleted: boolean; alias: string }> {
		return this.request<{ deleted: boolean; alias: string }>(
			'DELETE',
			`/admin/api/workspaces/${encodeURIComponent(alias)}`
		);
	}

	rotateOAuthSecret(mode: RotationMode): Promise<OAuthClientSecretRotationResult> {
		return this.request<OAuthClientSecretRotationResult>(
			'POST',
			'/admin/api/security/oauth/rotate-secret',
			{ mode }
		);
	}

	revokePreviousOAuthSecret(): Promise<TokenStatusDto> {
		return this.request<TokenStatusDto>(
			'POST',
			'/admin/api/security/oauth/revoke-previous-secret',
			{}
		);
	}

	revokeOAuthSessions(): Promise<OAuthSessionsRevocationResult> {
		return this.request<OAuthSessionsRevocationResult>(
			'POST',
			'/admin/api/security/oauth/revoke-sessions',
			{}
		);
	}

	rotateToken(mode: RotationMode): Promise<StaticTokenRotationResult> {
		return this.request<StaticTokenRotationResult>('POST', '/admin/api/security/token/rotate', {
			mode
		});
	}

	revokePreviousToken(): Promise<TokenStatusDto> {
		return this.request<TokenStatusDto>('POST', '/admin/api/security/token/revoke-previous', {});
	}

	validateSdlcBundle(path: string | null): Promise<SdlcBundleStatusDto> {
		return this.request<SdlcBundleStatusDto>('POST', '/admin/api/settings/sdlc-bundle/validate', {
			path
		});
	}

	updateSdlcBundle(
		path: string | null,
		useBuiltInSdlcPack?: boolean | null
	): Promise<SdlcBundleStatusDto> {
		const payload: { path: string | null; useBuiltInSdlcPack?: boolean | null } = { path };
		if (useBuiltInSdlcPack !== undefined) {
			payload.useBuiltInSdlcPack = useBuiltInSdlcPack;
		}
		return this.request<SdlcBundleStatusDto>('PUT', '/admin/api/settings/sdlc-bundle', payload);
	}

	getTelemetry(days = 30): Promise<TokenSavingsSummaryDto> {
		return this.request<TokenSavingsSummaryDto>(
			'GET',
			`/admin/api/telemetry?days=${encodeURIComponent(String(days))}`
		);
	}

	getGeminiSkillTemplate(): Promise<GeminiSkillTemplateDto> {
		return this.request<GeminiSkillTemplateDto>('GET', '/admin/api/settings/gemini-skill');
	}

	exportAuditJsonl(): Promise<string> {
		if (typeof window !== 'undefined' && typeof document !== 'undefined') {
			window.location.assign('/admin/api/audit/export');
		}
		return Promise.resolve('/admin/api/audit/export');
	}
}
