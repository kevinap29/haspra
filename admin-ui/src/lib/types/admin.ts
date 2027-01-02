export type AutoApproveMode = 'off' | 'safe' | 'full';
export type WorkspacePolicy = 'ReadOnly' | 'AskApprove';
export type AutoApproveOverride = 'FollowGlobal' | 'AlwaysAsk' | 'Safe';
export type RotationMode = 'grace_10m' | 'revoke_now';
export type ApprovalDecisionAction = 'once' | 'session' | 'reject';
export type RevokeActionType = 'oauth_secret_now' | 'oauth_sessions' | 'pat_now';

export interface RevokeConfirmRequest {
	action: RevokeActionType;
	title: string;
	description: string;
}

export interface OAuthRevealData {
	mcpEndpointUrl: string;
	clientId: string;
	plaintextClientSecret: string;
}

export interface TokenRevealData {
	plaintextToken: string;
	headerSnippet: string;
}

export interface HostInfoDto {
	version: string;
	osRid: string;
	mcpPort: number;
	adminPort: number;
	mcpPublicUrl: string;
	allowedHosts: string[];
	processGuardKind: string;
	tokenStorageKind: string;
	sdlcGuardrailStatus: string;
	sdlcBundlePath: string | null;
	useBuiltInSdlcPack?: boolean | null;
	builtInSdlcPackAvailable?: boolean;
}

export interface LoopBreakerStatusDto {
	triggered: boolean;
	reason: string | null;
	mutationsInWindow: number;
	maxMutationsPerMinute: number;
	consecutiveFailures: number;
	maxConsecutiveFailures: number;
	lastFailedCommand: string | null;
}

export interface SystemModeDto {
	autoApproveMode: AutoApproveMode;
	isPaused: boolean;
	loopBreaker: LoopBreakerStatusDto;
	autoApproveFullExpiresUtc?: string | null;
}

export interface SessionScopeOptionDto {
	scope: string;
	label: string;
}

export interface EditDiffLineDto {
	type: 'hunk' | 'add' | 'del' | 'ctx' | string;
	oldNum: number | null;
	newNum: number | null;
	text: string;
}

export interface PreparedEditFileDto {
	path: string;
	op: 'EDIT' | 'CREATE' | 'OVERWRITE' | 'DELETE' | string;
	encoding: string;
	lineEnding: string;
	baseFileHash: string;
	sizeBytes: number | null;
	hunkCount: number;
	additions: number;
	deletions: number;
	diffLines?: EditDiffLineDto[] | null;
	deletePreviewLines?: string[] | null;
}

export interface AntiSlopFindingDto {
	severity: 'ERROR' | 'WARNING' | string;
	rule: string;
	filePath: string;
	lineNumber: number | null;
	snippet: string;
}

export interface EditApprovalPayloadDto {
	dominantOp: string;
	totalAdditions: number;
	totalDeletions: number;
	atomicPreCheckOk: boolean;
	files: PreparedEditFileDto[];
	antiSlopFindings?: AntiSlopFindingDto[] | null;
	hasAntiSlopDefects?: boolean;
}

export interface CheckApprovalPayloadDto {
	preset: string | null;
	executable: string;
	arguments: string[];
	workingDir: string;
	guardrailStatus: string;
	guardrailRulesChecked: string[];
}

export interface OAuthApprovalPayloadDto {
	clientId: string;
	clientName: string;
	redirectHost: string;
	redirectUri: string;
	scope: string;
	pkceMethod: string;
	sourceIp: string;
	accessTokenTtlHours: number;
	refreshTokenTtlDays: number;
}

export interface PendingApprovalDto {
	id: string;
	requestId: string;
	tool: 'apply_edits' | 'run_checks' | 'oauth_authorize' | string;
	workspace: string;
	branch: string;
	createdUtc: string;
	expiresUtc: string;
	timeoutSeconds: number;
	lastHeartbeatUtc: string;
	highRisk: boolean;
	highRiskReason: string | null;
	sessionScopeOptions: SessionScopeOptionDto[];
	editPayload?: EditApprovalPayloadDto | null;
	checkPayload?: CheckApprovalPayloadDto | null;
	oAuthPayload?: OAuthApprovalPayloadDto | null;
	oauthPayload?: OAuthApprovalPayloadDto | null;
}

export interface ActiveProcessDto {
	pid: number;
	requestId: string;
	workspace: string;
	commandSummary: string;
	processGuard: string;
	startedUtc: string;
	status: string;
	exitCode: number | null;
	tailLines: string[];
}

export interface SessionRuleDto {
	id: string;
	tool: string;
	workspace: string;
	pattern: string;
	label: string;
	createdUtc: string;
	hitCount: number;
	expiresUtc?: string | null;
}

export interface WorkspaceDto {
	alias: string;
	rootPath: string;
	enabled: boolean;
	policy: WorkspacePolicy;
	autoApproveOverride: AutoApproveOverride;
	protectedBranches: string[];
	currentBranch: string | null;
	isOnProtectedBranch: boolean;
	gitignoreFileCount: number;
	gitignoreRuleCount: number;
	pathExists: boolean;
}

export interface WorkspaceUpsertRequest {
	alias?: string;
	rootPath: string;
	enabled: boolean;
	policy: WorkspacePolicy;
	autoApproveOverride: AutoApproveOverride;
	protectedBranches: string[];
}

export interface OAuthTokenStatusDto {
	clientId: string;
	clientSecretFingerprint: string;
	clientSecretCreatedUtc: string;
	lastOAuthUsedUtc: string | null;
	activeSessionsCount: number;
	accessTokenTtlHours: number;
	refreshTokenTtlDays: number;
	previousClientSecretFingerprint: string | null;
	previousClientSecretExpiresUtc: string | null;
}

export interface TokenStatusDto {
	activeFingerprint: string;
	createdUtc: string;
	lastUsedUtc: string | null;
	storageKind: string;
	previousFingerprint: string | null;
	previousExpiresUtc: string | null;
	oAuth?: OAuthTokenStatusDto | null;
	oauth?: OAuthTokenStatusDto | null;
}

export interface AuditEntryDetailsDto {
	decisionReason: string;
	touchedFiles?: string[] | null;
	outputBytes?: number | null;
	outputCapBytes?: number | null;
	spillId?: string | null;
	rejectReason?: string | null;
	command?: string | null;
	rawBytes?: number | null;
	isSpillRead?: boolean | null;
}

export interface AuditEntryDto {
	id: string;
	timestampUtc: string;
	requestId: string;
	tool: string;
	workspace: string;
	decision: string;
	gate: number;
	errorCode: string | null;
	durationMs: number;
	summary: string;
	details: AuditEntryDetailsDto;
}

export interface TokenSavingsToolBreakdownDto {
	tool: string;
	calls: number;
	rawBytes: number;
	returnedBytes: number;
	savedBytes: number;
	estimatedTokensSaved: number;
	spillCount: number;
}

export interface TokenSavingsSummaryDto {
	windowDays: number;
	totalCalls: number;
	budgetedCalls: number;
	spillCount: number;
	totalRawBytes: number;
	totalReturnedBytes: number;
	savedBytes: number;
	savingsPercent: number;
	estimatedTokensSaved: number;
	byTool: TokenSavingsToolBreakdownDto[];
	grossSavedBytes?: number;
	spillReadBytes?: number;
	spillReadCalls?: number;
}

export interface BootstrapStateDto {
	host: HostInfoDto;
	mode: SystemModeDto;
	pendingApprovals: PendingApprovalDto[];
	activeProcesses: ActiveProcessDto[];
	sessionRules: SessionRuleDto[];
	workspaces: WorkspaceDto[];
	tokenStatus: TokenStatusDto;
	hardGuardrails: string[];
	auditLogs: AuditEntryDto[];
	telemetry?: TokenSavingsSummaryDto | null;
}

export interface SdlcBundleStatusDto {
	isValid: boolean;
	status: string;
	configuredPath: string | null;
	normalizedStoredPath: string | null;
	resolvedRootPath: string | null;
	directoryExists: boolean;
	hasGuardrailsScript: boolean;
	hasVerifyGateScript: boolean;
	hasAgentsDir: boolean;
	hasRulesDir: boolean;
	hasSkillsDir: boolean;
	nodeAvailable: boolean;
	warning?: string | null;
	error?: string | null;
	useBuiltInSdlcPack?: boolean | null;
}

export interface GeminiSkillTemplateDto {
	skillName: string;
	fileName: string;
	markdown: string;
}

export interface StaticTokenRotationResult {
	plaintextToken: string;
	mcpEndpointUrl: string;
	tokenStatus: TokenStatusDto;
}

export interface OAuthClientSecretRotationResult {
	clientId: string;
	plaintextClientSecret: string;
	mcpEndpointUrl: string;
	tokenStatus: TokenStatusDto;
}

export interface OAuthSessionsRevocationResult {
	revokedCount: number;
	tokenStatus: TokenStatusDto;
}

export interface ApprovalResolveRequest {
	decision: ApprovalDecisionAction;
	sessionScope?: string | null;
	reason?: string | null;
}

export interface ApprovalResolveResponse {
	id: string;
	status: string;
}

export interface ApprovalHeartbeatEvent {
	id: string;
	lastHeartbeatUtc: string;
}

export interface ApprovalResolvedEvent {
	id: string;
	decision: string;
}

export type SseEventType =
	| 'snapshot'
	| 'pending_approval'
	| 'approval_heartbeat'
	| 'approval_resolved'
	| 'process_state'
	| 'audit_entry'
	| 'mode_changed'
	| 'session_rules_updated'
	| 'workspaces_updated'
	| 'token_status_changed'
	| 'host_updated'
	| '_stream_open'
	| '_stream_error'
	| '_stream_closed';
