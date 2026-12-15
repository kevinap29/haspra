namespace Haspra.Core.Common;

public sealed record HaspraError(
    string ErrorCode,
    int Gate,
    string Message,
    bool Retryable,
    IReadOnlyDictionary<string, string[]>? ValidationErrors = null);

public static class HaspraErrorCodes
{
    public const string AuthInvalid = "AUTH_INVALID";
    public const string HaspraPaused = "HASPRA_PAUSED";
    public const string PathEscape = "PATH_ESCAPE";
    public const string SecretDenied = "SECRET_DENIED";
    public const string WorkspaceReadOnly = "WORKSPACE_READONLY";
    public const string WorkspaceNotFound = "WORKSPACE_NOT_FOUND";
    public const string WorkspaceAlreadyExists = "WORKSPACE_ALREADY_EXISTS";
    public const string WorkspaceDisabled = "WORKSPACE_DISABLED";
    public const string ProtectedBranch = "PROTECTED_BRANCH";
    public const string GuardrailBlocked = "GUARDRAIL_BLOCKED";
    public const string GuardrailUnavailable = "GUARDRAIL_UNAVAILABLE";
    public const string LoopBreakerTripped = "LOOP_BREAKER_TRIPPED";
    public const string ApprovalRejected = "APPROVAL_REJECTED";
    public const string ApprovalTimeout = "APPROVAL_TIMEOUT";
    public const string ApprovalQueueFull = "APPROVAL_QUEUE_FULL";
    public const string ApprovalNotFound = "APPROVAL_NOT_FOUND";
    public const string ApprovalAlreadyResolved = "APPROVAL_ALREADY_RESOLVED";
    public const string ClientDisconnected = "CLIENT_DISCONNECTED";
    public const string ConflictModifiedOnDisk = "CONFLICT_MODIFIED_ON_DISK";
    public const string FileAlreadyExists = "FILE_ALREADY_EXISTS";
    public const string FileNotFound = "FILE_NOT_FOUND";
    public const string DirectoryDeleteForbidden = "DIRECTORY_DELETE_FORBIDDEN";
    public const string AtomicCommitFailed = "ATOMIC_COMMIT_FAILED";
    public const string BinaryFileUnsupported = "BINARY_FILE_UNSUPPORTED";
    public const string HunkTargetNotFound = "HUNK_TARGET_NOT_FOUND";
    public const string AmbiguousHunkTarget = "AMBIGUOUS_HUNK_TARGET";
    public const string OverlappingHunks = "OVERLAPPING_HUNKS";
    public const string TooManyConcurrentProcesses = "TOO_MANY_CONCURRENT_PROCESSES";
    public const string NotAGitRepository = "NOT_A_GIT_REPOSITORY";
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string ProcessKilled = "PROCESS_KILLED";
    public const string PayloadTooLarge = "PAYLOAD_TOO_LARGE";
    public const string CsrfInvalid = "CSRF_INVALID";
    public const string SpillNotFound = "SPILL_NOT_FOUND";
    public const string ProcessNotFound = "PROCESS_NOT_FOUND";
    public const string PathNotFound = "PATH_NOT_FOUND";
    public const string SessionRuleNotFound = "SESSION_RULE_NOT_FOUND";
    public const string InternalError = "INTERNAL_ERROR";
}
