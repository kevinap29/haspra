namespace Haspra.Core.Common;

public interface IHaspraRequestContext
{
    string RequestId { get; }
    string? AuditDecision { get; set; }
    string? AuditDecisionReason { get; set; }
    string? AuditSummary { get; set; }
    IReadOnlyList<string>? AuditTouchedFiles { get; set; }
    long? AuditRawBytes { get; set; }
    long? AuditOutputBytes { get; set; }
    long? AuditOutputCapBytes { get; set; }
    string? AuditSpillId { get; set; }
    bool AuditIsSpillRead { get; set; }
    string? AuditRejectReason { get; set; }
    string? AuditCommand { get; set; }
}

public sealed class HaspraRequestContext : IHaspraRequestContext
{
    public string RequestId { get; } = Guid.NewGuid().ToString("N")[..12];
    public string? AuditDecision { get; set; }
    public string? AuditDecisionReason { get; set; }
    public string? AuditSummary { get; set; }
    public IReadOnlyList<string>? AuditTouchedFiles { get; set; }
    public long? AuditRawBytes { get; set; }
    public long? AuditOutputBytes { get; set; }
    public long? AuditOutputCapBytes { get; set; }
    public string? AuditSpillId { get; set; }
    public bool AuditIsSpillRead { get; set; }
    public string? AuditRejectReason { get; set; }
    public string? AuditCommand { get; set; }
}

public sealed record AuditEntryDetailsDto(
    string DecisionReason,
    IReadOnlyList<string>? TouchedFiles = null,
    long? OutputBytes = null,
    long? OutputCapBytes = null,
    string? SpillId = null,
    string? RejectReason = null,
    string? Command = null,
    long? RawBytes = null,
    bool? IsSpillRead = null);

public sealed record AuditEntryDto(
    string Id,
    string TimestampUtc,
    string RequestId,
    string Tool,
    string Workspace,
    string Decision,
    int Gate,
    string? ErrorCode,
    long DurationMs,
    string Summary,
    AuditEntryDetailsDto Details);

public interface IHaspraPathProvider
{
    string DataDirectory { get; }
    string CacheDirectory { get; }
    string SpillsDirectory { get; }
    string ConfigFilePath { get; }
    string DatabaseFilePath { get; }
    string SecretsFilePath { get; }
    void EnsureDirectoriesExist();
}

public interface ISecretProtector
{
    string StorageKind { get; }
    byte[] Protect(byte[] plaintext);
    byte[] Unprotect(byte[] protectedBytes);
    Task WriteProtectedFileAsync(string path, byte[] plaintext, CancellationToken ct = default);
    Task<byte[]?> ReadProtectedFileAsync(string path, CancellationToken ct = default);
}

public enum HaspraTokenKind
{
    None = 0,
    StaticPat = 1,
    OAuthAccessToken = 2
}

public sealed record TokenAuthResult(
    bool IsAuthenticated,
    HaspraTokenKind TokenKind,
    string? Fingerprint,
    string? ErrorReason = null);

public sealed record SecretBootstrapResult(
    bool WasCreated,
    string? OAuthClientId,
    string? PlaintextOAuthClientSecret,
    string? PlaintextStaticPat);

public sealed record OAuthTokenStatusDto(
    string ClientId,
    string ClientSecretFingerprint,
    DateTime ClientSecretCreatedUtc,
    DateTime? LastOAuthUsedUtc,
    int ActiveSessionsCount,
    int AccessTokenTtlHours,
    int RefreshTokenTtlDays,
    string? PreviousClientSecretFingerprint,
    DateTime? PreviousClientSecretExpiresUtc);

public sealed record TokenStatusDto(
    string ActiveFingerprint,
    DateTime CreatedUtc,
    DateTime? LastUsedUtc,
    string StorageKind,
    string? PreviousFingerprint,
    DateTime? PreviousExpiresUtc,
    OAuthTokenStatusDto OAuth);

public sealed record StaticTokenRotationResult(
    string PlaintextToken,
    string McpEndpointUrl,
    TokenStatusDto TokenStatus);

public sealed record OAuthClientSecretRotationResult(
    string ClientId,
    string PlaintextClientSecret,
    string McpEndpointUrl,
    TokenStatusDto TokenStatus);

public sealed record OAuthSessionsRevocationResult(
    int RevokedCount,
    TokenStatusDto TokenStatus);

public sealed record OAuthClientValidationResult(
    bool IsValid,
    string? ErrorReason = null);

public sealed record OAuthSessionIssuanceResult(
    string SessionId,
    string AccessToken,
    string RefreshToken,
    int ExpiresInSeconds,
    TokenStatusDto TokenStatus);

public sealed record OAuthRefreshResult(
    bool Succeeded,
    bool ReplayDetected,
    string? ErrorCode,
    string? ErrorDescription,
    OAuthSessionIssuanceResult? Issuance = null,
    TokenStatusDto? TokenStatus = null);

public interface IBearerTokenAuthService
{
    Task<SecretBootstrapResult> EnsureInitializedAsync(CancellationToken ct = default);
    Task<TokenAuthResult> ValidateBearerTokenAsync(string rawToken, CancellationToken ct = default);
    Task<TokenStatusDto> GetStatusAsync(CancellationToken ct = default);
    Task ReloadIfChangedAsync(CancellationToken ct = default);
    Task<bool> ReloadIfChangedAndCheckUpdatedAsync(CancellationToken ct = default);
    Task<StaticTokenRotationResult> RotateStaticTokenAsync(string mode, CancellationToken ct = default);
    Task<TokenStatusDto> RevokePreviousStaticTokenAsync(CancellationToken ct = default);
    Task<OAuthClientSecretRotationResult> RotateOAuthClientSecretAsync(string mode, CancellationToken ct = default);
    Task<TokenStatusDto> RevokePreviousOAuthClientSecretAsync(CancellationToken ct = default);
    Task<OAuthSessionsRevocationResult> RevokeAllOAuthSessionsAsync(CancellationToken ct = default);
    Task<OAuthClientValidationResult> ValidateOAuthClientAsync(string clientId, string? clientSecret, bool requireSecret, CancellationToken ct = default);
    Task<OAuthSessionIssuanceResult> IssueOAuthSessionAsync(string redirectHost, CancellationToken ct = default);
    Task<OAuthRefreshResult> RefreshOAuthSessionAsync(string rawRefreshToken, CancellationToken ct = default);
    Task<bool> RevokeOAuthTokenAsync(string rawToken, CancellationToken ct = default);
}

public sealed record PathGuardResult(
    bool IsAllowed,
    string? ResolvedFullPath,
    string? NormalizedRelativePath,
    HaspraError? Error = null)
{
    public static PathGuardResult Allowed(string fullPath, string relativePath) =>
        new(true, fullPath, relativePath, null);

    public static PathGuardResult Denied(HaspraError error) =>
        new(false, null, null, error);
}

public interface IWorkspacePathGuard
{
    IReadOnlyList<string> HardSecretDenylistPatterns { get; }
    PathGuardResult ValidateWorkspaceRootPath(string rootPath);
    PathGuardResult ResolveAndValidatePath(string workspaceRootPath, string relativePath, bool allowNonExistentTarget = false);
    bool IsSecretPath(string relativePath);
}

public sealed record GitIgnoreStats(int FileCount, int RuleCount);

public interface IGitIgnoreMatcher
{
    bool IsIgnored(string workspaceRootPath, string relativePath, bool isDirectory);
    GitIgnoreStats GetStats(string workspaceRootPath);
    void InvalidateCache(string? workspaceRootPath = null);
}

public interface IOutputRedactor
{
    string Redact(string input);
}

public sealed record CodeSearchQuery(
    string Type,
    string Pattern,
    string? Path = null,
    bool CaseSensitive = true,
    int ContextLines = 0,
    int MaxResults = 40,
    string OutputMode = "content");

public sealed record CodeSearchQueryResult(
    int QueryIndex,
    IReadOnlyList<string> Matches,
    int MatchCount);

public interface ICodeSearchEngine
{
    Task<Result<IReadOnlyList<CodeSearchQueryResult>>> SearchAsync(
        string workspaceRootPath,
        IReadOnlyList<CodeSearchQuery> queries,
        CancellationToken ct = default);
}

public sealed record OutlineSymbolDto(string Name, string Kind, int StartLine, int EndLine);

public sealed record OutlineFileDto(string Path, string Language, IReadOnlyList<OutlineSymbolDto> Symbols);

public interface IOutlineExtractor
{
    Task<Result<OutlineFileDto>> ExtractOutlineAsync(
        string workspaceRootPath,
        string relativePath,
        string resolvedFullPath,
        CancellationToken ct = default);
}

public sealed record GitBranchInfo(bool IsGitRepository, string? CurrentBranch, bool IsOnProtectedBranch);

public sealed record GitReadOnlyResult(string? Branch, bool IsOnProtectedBranch, string Output);

public interface IGitContextService
{
    Task<GitBranchInfo> GetBranchInfoAsync(
        string workspaceRootPath,
        IReadOnlyList<string> protectedBranches,
        CancellationToken ct = default);

    Task<Result<GitReadOnlyResult>> ExecuteReadOnlyAsync(
        string workspaceRootPath,
        string mode,
        string? relativePath,
        IReadOnlyList<string> protectedBranches,
        CancellationToken ct = default);
}

public sealed record SpillBudgetResult(
    string InlineText,
    bool Truncated,
    string? SpillId,
    int TotalLines,
    int TotalBytes);

public sealed record SpillSliceResult(
    string SpillId,
    int StartLine,
    int EndLine,
    int TotalLines,
    string Content);

public interface ISpillCacheStore
{
    Task<SpillBudgetResult> ApplyBudgetAsync(string fullText, CancellationToken ct = default);
    string TruncateInline(string text);
    Task<Result<SpillSliceResult>> ReadSpillSliceAsync(string spillId, int startLine, int endLine, CancellationToken ct = default);
    void PurgeAll();
}

public interface IHaspraEventBroadcaster
{
    Task PublishAsync(string eventName, object payload, CancellationToken ct = default);
}

public interface ISystemControlState
{
    bool IsPaused { get; }
    string AutoApproveMode { get; }
    DateTime? AutoApproveFullExpiresUtc { get; }
    void SetPaused(bool paused);
    void SetAutoApproveMode(string mode, DateTime? fullExpiresUtc = null);
    bool TryExpireFullModeIfElapsed(DateTime utcNow);
}

public sealed class SystemControlState : ISystemControlState
{
    private readonly object _sync = new();
    private volatile bool _isPaused;
    private string _autoApproveMode = "off";
    private DateTime? _autoApproveFullExpiresUtc;

    public bool IsPaused => _isPaused;

    public string AutoApproveMode
    {
        get
        {
            lock (_sync)
            {
                return _autoApproveMode;
            }
        }
    }

    public DateTime? AutoApproveFullExpiresUtc
    {
        get
        {
            lock (_sync)
            {
                return _autoApproveFullExpiresUtc;
            }
        }
    }

    public void SetPaused(bool paused) => _isPaused = paused;

    public void SetAutoApproveMode(string mode, DateTime? fullExpiresUtc = null)
    {
        var normalized = (mode ?? "off").Trim().ToLowerInvariant();
        if (normalized is not ("off" or "safe" or "full"))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), $"Unsupported auto-approve mode '{mode}'.");
        }

        lock (_sync)
        {
            _autoApproveMode = normalized;
            _autoApproveFullExpiresUtc = normalized == "full" ? fullExpiresUtc : null;
        }
    }

    public bool TryExpireFullModeIfElapsed(DateTime utcNow)
    {
        lock (_sync)
        {
            if (_autoApproveMode == "full" &&
                _autoApproveFullExpiresUtc is DateTime expiresUtc &&
                utcNow >= expiresUtc)
            {
                _autoApproveMode = "off";
                _autoApproveFullExpiresUtc = null;
                return true;
            }

            return false;
        }
    }
}

public sealed record EditHunkSpec(
    string Target,
    string Replacement,
    int? StartLine = null,
    int? EndLine = null,
    bool ReplaceAll = false);

public sealed record EditFileOperationSpec(
    string Path,
    string Op,
    string? Content = null,
    IReadOnlyList<EditHunkSpec>? Hunks = null);

public sealed record EditDiffLineDto(
    string Type,
    int? OldNum,
    int? NewNum,
    string Text);

public sealed record PreparedEditFileDto(
    string Path,
    string Op,
    string Encoding,
    string LineEnding,
    string BaseFileHash,
    long? SizeBytes,
    int HunkCount,
    int Additions,
    int Deletions,
    IReadOnlyList<EditDiffLineDto>? DiffLines = null,
    IReadOnlyList<string>? DeletePreviewLines = null);

public sealed record AntiSlopFindingDto(
    string Severity,
    string Rule,
    string FilePath,
    int? LineNumber,
    string Snippet);

public sealed record EditApprovalPayloadDto(
    string DominantOp,
    int TotalAdditions,
    int TotalDeletions,
    bool AtomicPreCheckOk,
    IReadOnlyList<PreparedEditFileDto> Files,
    IReadOnlyList<AntiSlopFindingDto>? AntiSlopFindings = null,
    bool HasAntiSlopDefects = false);

public sealed record PreparedEditFilePlan(
    string RelativePath,
    string ResolvedFullPath,
    string Op,
    string BaseFileHash,
    bool HadUtf8Bom,
    string LineEnding,
    byte[]? NewContentBytes,
    long? OriginalSizeBytes,
    int HunkCount,
    int Additions,
    int Deletions,
    IReadOnlyList<EditDiffLineDto>? DiffLines,
    IReadOnlyList<string>? DeletePreviewLines);

public sealed record PreparedEditPlan(
    EditApprovalPayloadDto ApprovalPayload,
    string DiffPreview,
    IReadOnlyList<PreparedEditFilePlan> Files);

public sealed record AppliedEditFileResult(
    string Path,
    string Op,
    int Additions,
    int Deletions,
    string? NewFileHash);

public sealed record AtomicEditCommitResult(
    IReadOnlyList<AppliedEditFileResult> Files);

public interface IAtomicEditEngine
{
    Task<Result<PreparedEditPlan>> PrepareAsync(
        string workspaceRootPath,
        IReadOnlyList<EditFileOperationSpec> edits,
        CancellationToken ct = default);

    Task<Result<AtomicEditCommitResult>> CommitAsync(
        string workspaceAlias,
        string workspaceRootPath,
        PreparedEditPlan plan,
        CancellationToken ct = default);
}

public sealed record GuardrailCommandSpec(
    string WorkspaceRootPath,
    string WorkingDirectory,
    string? Preset = null,
    IReadOnlyList<string>? PresetFlags = null,
    string? Executable = null,
    IReadOnlyList<string>? Arguments = null);

public sealed record GuardrailEvaluationResult(
    string ResolvedExecutable,
    IReadOnlyList<string> ResolvedArguments,
    string CommandLineSummary,
    IReadOnlyList<string> RulesChecked,
    bool UsedSdlcScript,
    bool UseNativeVerifyGate = false);

public interface ISdlcGuardrailBridge
{
    string GuardrailStatus { get; }

    Task<Result<GuardrailEvaluationResult>> EvaluateAndResolveAsync(
        GuardrailCommandSpec spec,
        CancellationToken ct = default);
}

public sealed record SdlcBundlePreference(
    string? SdlcBundlePath,
    bool? UseBuiltInSdlcPack);

public interface ISdlcBundleConfigStore
{
    string? CurrentPath { get; }
    bool? UseBuiltInSdlcPack { get; }

    Task<Result<string?>> SetPathAsync(string? normalizedPath, CancellationToken ct = default);
    Task<Result<SdlcBundlePreference>> SetPreferenceAsync(
        string? normalizedPath,
        bool? useBuiltInSdlcPack,
        CancellationToken ct = default);
}

public sealed record SdlcBundleStatusDto(
    bool IsValid,
    string Status,
    string? ConfiguredPath,
    string? NormalizedStoredPath,
    string? ResolvedRootPath,
    bool DirectoryExists,
    bool HasGuardrailsScript,
    bool HasVerifyGateScript,
    bool HasAgentsDir,
    bool HasRulesDir,
    bool HasSkillsDir,
    bool NodeAvailable,
    string? Warning = null,
    string? Error = null,
    bool? UseBuiltInSdlcPack = null);

public sealed record ActiveProcessDto(
    int Pid,
    string RequestId,
    string Workspace,
    string CommandSummary,
    string ProcessGuard,
    string StartedUtc,
    string Status,
    int? ExitCode,
    IReadOnlyList<string> TailLines);

public interface IProcessGuard : IDisposable
{
    string GuardKind { get; }
    void Attach(System.Diagnostics.Process process);
    void TerminateTree(System.Diagnostics.Process process);
}

public interface IProcessGuardFactory
{
    string GuardKind { get; }
    IProcessGuard CreatePerProcessGuard();
}

public interface IActiveProcessRegistry
{
    IReadOnlyList<ActiveProcessDto> GetActiveProcesses();
    bool TryGet(int pid, out ActiveProcessDto? process);
    Task<Result<ActiveProcessDto>> KillProcessAsync(int pid, CancellationToken ct = default);
    Task KillAllAsync(CancellationToken ct = default);
}

public sealed record ControlledProcessRequest(
    string RequestId,
    string WorkspaceAlias,
    string WorkingDirectory,
    string Executable,
    IReadOnlyList<string> Arguments,
    string CommandSummary,
    int? TimeoutSeconds = null);

public sealed record ControlledProcessResult(
    int ExitCode,
    bool TimedOut,
    bool KilledByUser,
    long DurationMs,
    string Stdout,
    string Stderr,
    bool Truncated,
    string? SpillId,
    long RawBytes = 0);

public interface IControlledProcessRunner
{
    Task<Result<ControlledProcessResult>> ExecuteAsync(
        ControlledProcessRequest request,
        CancellationToken ct = default);
}

public sealed record NativeVerifyGateRequest(
    string RequestId,
    string WorkspaceAlias,
    string WorkspaceRootPath,
    bool SkipSecurity = false,
    bool Strict = false,
    int? TimeoutSeconds = null);

public interface INativeVerifyGateRunner
{
    Task<Result<ControlledProcessResult>> ExecuteAsync(
        NativeVerifyGateRequest request,
        CancellationToken ct = default);
}

public sealed record LoopBreakerStatusDto(
    bool Triggered,
    string? Reason,
    int MutationsInWindow,
    int MaxMutationsPerMinute,
    int ConsecutiveFailures,
    int MaxConsecutiveFailures,
    string? LastFailedCommand);

public sealed record SystemModeDto(
    string AutoApproveMode,
    bool IsPaused,
    LoopBreakerStatusDto LoopBreaker,
    string? AutoApproveFullExpiresUtc = null);

public sealed record SessionRuleDto(
    string Id,
    string Tool,
    string Workspace,
    string Pattern,
    string Label,
    string CreatedUtc,
    int HitCount,
    string? ExpiresUtc = null);

public sealed record SessionScopeOptionDto(
    string Scope,
    string Label);

public sealed record CheckApprovalPayloadDto(
    string? Preset,
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDir,
    string GuardrailStatus,
    IReadOnlyList<string> GuardrailRulesChecked);

public sealed record OAuthApprovalPayloadDto(
    string ClientId,
    string ClientName,
    string RedirectHost,
    string RedirectUri,
    string Scope,
    string PkceMethod,
    string SourceIp,
    int AccessTokenTtlHours,
    int RefreshTokenTtlDays);

public sealed record PendingApprovalDto(
    string Id,
    string RequestId,
    string Tool,
    string Workspace,
    string Branch,
    string CreatedUtc,
    string ExpiresUtc,
    int TimeoutSeconds,
    string LastHeartbeatUtc,
    bool HighRisk,
    string? HighRiskReason,
    IReadOnlyList<SessionScopeOptionDto> SessionScopeOptions,
    EditApprovalPayloadDto? EditPayload = null,
    CheckApprovalPayloadDto? CheckPayload = null,
    OAuthApprovalPayloadDto? OAuthPayload = null);

public sealed record ApprovalRequestSpec(
    string RequestId,
    string Tool,
    string Workspace,
    string Branch,
    bool HighRisk,
    string? HighRiskReason,
    IReadOnlyList<SessionScopeOptionDto> SessionScopeOptions,
    EditApprovalPayloadDto? EditPayload = null,
    CheckApprovalPayloadDto? CheckPayload = null,
    OAuthApprovalPayloadDto? OAuthPayload = null,
    int? OverrideTimeoutSeconds = null);

public sealed record ApprovalDecisionOutcome(
    string ApprovalId,
    string Decision,
    string? SessionScope,
    string? Reason,
    SessionRuleDto? CreatedSessionRule = null);

public sealed record ApprovalResolveResponse(
    string Id,
    string Status);

public interface IApprovalGateService
{
    IReadOnlyList<PendingApprovalDto> GetPendingApprovals();

    Task<Result<ApprovalDecisionOutcome>> WaitForApprovalAsync(
        ApprovalRequestSpec spec,
        Func<int, string, Task>? onProgressHeartbeat = null,
        CancellationToken ct = default);

    Task<Result<ApprovalResolveResponse>> ResolveAsync(
        string id,
        string decision,
        string? sessionScope = null,
        string? reason = null,
        CancellationToken ct = default);

    Task RejectAllPendingAsync(string reason, CancellationToken ct = default);
}

public interface ISessionRuleStore
{
    IReadOnlyList<SessionRuleDto> GetRules();

    Task<SessionRuleDto> AddRuleAsync(
        string tool,
        string workspace,
        string pattern,
        string label,
        CancellationToken ct = default);

    SessionRuleDto? TryMatchApplyEdits(
        string workspace,
        IReadOnlyList<string> relativePaths,
        bool containsDelete);

    SessionRuleDto? TryMatchRunChecks(
        string workspace,
        string? preset,
        string? executable,
        IReadOnlyList<string>? arguments);

    Task<bool> RemoveRuleAsync(string id, CancellationToken ct = default);

    Task<int> RemoveRulesForWorkspaceAsync(string workspace, CancellationToken ct = default);

    Task ClearAllAsync(CancellationToken ct = default);
}

public sealed record LoopBreakerCheckResult(
    bool JustTripped,
    string? Reason,
    LoopBreakerStatusDto Status);

public interface ILoopBreaker
{
    LoopBreakerStatusDto GetStatus();
    SystemModeDto GetSystemModeSnapshot();
    Task<bool> EnsureAutoApproveFullNotExpiredAsync(CancellationToken ct = default);

    Task<LoopBreakerCheckResult> RecordMutationAttemptAsync(
        string workspaceAlias,
        string tool,
        string normalizedActionKey,
        CancellationToken ct = default);

    Task<LoopBreakerCheckResult> RecordActionOutcomeAsync(
        string workspaceAlias,
        string tool,
        string normalizedActionKey,
        bool succeeded,
        string commandLabel,
        CancellationToken ct = default);

    void ResetOnModeChange();

    Task<SystemModeDto> DismissAsync(CancellationToken ct = default);
}

public sealed record OAuthAuthorizeRequest(
    string? ResponseType,
    string? ClientId,
    string? RedirectUri,
    string? Scope,
    string? State,
    string? CodeChallenge,
    string? CodeChallengeMethod,
    string SourceIp,
    bool IsSecureTransport,
    string? CspScriptNonce = null);

public sealed record OAuthAuthorizeStartResult(
    int HttpStatusCode,
    string? ReqId,
    string? PollCookieToken,
    string? HtmlBody,
    string? RedirectUrl,
    string? ErrorCode,
    string? ErrorDescription,
    int? RetryAfterSeconds = null);

public sealed record OAuthAuthorizeStatusResult(
    int HttpStatusCode,
    string Status,
    string? RedirectUrl = null,
    int? ExpiresInSeconds = null,
    string? Message = null);

public sealed record OAuthTokenRequest(
    string? GrantType,
    string? ClientId,
    string? ClientSecret,
    string? Code,
    string? RedirectUri,
    string? CodeVerifier,
    string? RefreshToken);

public sealed record OAuthTokenResponseResult(
    int HttpStatusCode,
    string? AccessToken = null,
    string? TokenType = null,
    int? ExpiresIn = null,
    string? RefreshToken = null,
    string? Scope = null,
    string? Error = null,
    string? ErrorDescription = null);

public sealed record OAuthRevokeRequest(
    string? ClientId,
    string? ClientSecret,
    string? Token,
    string? TokenTypeHint);

public sealed record OAuthRevokeResponseResult(
    int HttpStatusCode,
    string? Error = null,
    string? ErrorDescription = null);

public interface IOAuth21Service
{
    Task<OAuthAuthorizeStartResult> StartAuthorizeAsync(OAuthAuthorizeRequest request, CancellationToken ct = default);
    Task<OAuthAuthorizeStatusResult> GetAuthorizeStatusAsync(string reqId, string? pollCookieToken, CancellationToken ct = default);
    Task<OAuthTokenResponseResult> ExchangeTokenAsync(OAuthTokenRequest request, CancellationToken ct = default);
    Task<OAuthRevokeResponseResult> RevokeTokenAsync(OAuthRevokeRequest request, CancellationToken ct = default);
    int ClearPendingAuthorizationCodes();
}

public sealed record HostInfoDto(
    string Version,
    string OsRid,
    int McpPort,
    int AdminPort,
    string McpPublicUrl,
    IReadOnlyList<string> AllowedHosts,
    string ProcessGuardKind,
    string TokenStorageKind,
    string SdlcGuardrailStatus,
    string? SdlcBundlePath,
    bool? UseBuiltInSdlcPack = null,
    bool BuiltInSdlcPackAvailable = false);

public sealed record WorkspaceDto(
    string Alias,
    string RootPath,
    bool Enabled,
    string Policy,
    string AutoApproveOverride,
    IReadOnlyList<string> ProtectedBranches,
    string? CurrentBranch,
    bool IsOnProtectedBranch,
    int GitignoreFileCount,
    int GitignoreRuleCount,
    bool PathExists);

public sealed record TokenSavingsToolBreakdownDto(
    string Tool,
    int Calls,
    long RawBytes,
    long ReturnedBytes,
    long SavedBytes,
    long EstimatedTokensSaved,
    int SpillCount);

public sealed record TokenSavingsSummaryDto(
    int WindowDays,
    int TotalCalls,
    int BudgetedCalls,
    int SpillCount,
    long TotalRawBytes,
    long TotalReturnedBytes,
    long SavedBytes,
    double SavingsPercent,
    long EstimatedTokensSaved,
    IReadOnlyList<TokenSavingsToolBreakdownDto> ByTool,
    long GrossSavedBytes = 0,
    long SpillReadBytes = 0,
    int SpillReadCalls = 0);

public sealed record BootstrapStateDto(
    HostInfoDto Host,
    SystemModeDto Mode,
    IReadOnlyList<PendingApprovalDto> PendingApprovals,
    IReadOnlyList<ActiveProcessDto> ActiveProcesses,
    IReadOnlyList<SessionRuleDto> SessionRules,
    IReadOnlyList<WorkspaceDto> Workspaces,
    TokenStatusDto TokenStatus,
    IReadOnlyList<string> HardGuardrails,
    IReadOnlyList<AuditEntryDto> AuditLogs,
    TokenSavingsSummaryDto? Telemetry = null);

public sealed record AuditPruneResult(
    int DeletedByAge,
    int DeletedByCountCap,
    int TotalDeleted);

public interface IAuditRetentionPruner
{
    Task<AuditPruneResult> PruneAsync(
        int maxAgeDays = 30,
        int maxRows = 50_000,
        CancellationToken ct = default);
}
