namespace Haspra.Core.Common;

public interface IHaspraRequestContext
{
    string RequestId { get; }
}

public sealed class HaspraRequestContext : IHaspraRequestContext
{
    public string RequestId { get; } = Guid.NewGuid().ToString("N")[..12];
}

public sealed record AuditEntryDetailsDto(
    string DecisionReason,
    IReadOnlyList<string>? TouchedFiles = null,
    long? OutputBytes = null,
    long? OutputCapBytes = null,
    string? SpillId = null,
    string? RejectReason = null,
    string? Command = null);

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

public interface IBearerTokenAuthService
{
    Task<SecretBootstrapResult> EnsureInitializedAsync(CancellationToken ct = default);
    Task<TokenAuthResult> ValidateBearerTokenAsync(string rawToken, CancellationToken ct = default);
    Task<TokenStatusDto> GetStatusAsync(CancellationToken ct = default);
    Task ReloadIfChangedAsync(CancellationToken ct = default);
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
    void SetPaused(bool paused);
}

public sealed class SystemControlState : ISystemControlState
{
    private volatile bool _isPaused;
    public bool IsPaused => _isPaused;
    public void SetPaused(bool paused) => _isPaused = paused;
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

public sealed record EditApprovalPayloadDto(
    string DominantOp,
    int TotalAdditions,
    int TotalDeletions,
    bool AtomicPreCheckOk,
    IReadOnlyList<PreparedEditFileDto> Files);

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
    bool UsedSdlcScript);

public interface ISdlcGuardrailBridge
{
    string GuardrailStatus { get; }

    Task<Result<GuardrailEvaluationResult>> EvaluateAndResolveAsync(
        GuardrailCommandSpec spec,
        CancellationToken ct = default);
}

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
    string? SpillId);

public interface IControlledProcessRunner
{
    Task<Result<ControlledProcessResult>> ExecuteAsync(
        ControlledProcessRequest request,
        CancellationToken ct = default);
}
