using System.Collections.Concurrent;
using System.ComponentModel;
using Haspra.Core.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Haspra.Core.Features.Approvals;

public sealed class ApprovalGateService(
    IOptions<HaspraOptions> options,
    ISessionRuleStore sessionRuleStore,
    IHaspraEventBroadcaster broadcaster,
    ILogger<ApprovalGateService> logger) : IApprovalGateService
{
    private const int MaxRememberedFinalizedIds = 500;

    private readonly object _queueSync = new();
    private readonly Dictionary<string, PendingEntry> _pending = new(StringComparer.Ordinal);
    private readonly Queue<string> _finalizedOrder = new();
    private readonly HashSet<string> _finalizedSet = new(StringComparer.Ordinal);

    /// <summary>
    /// Heartbeat period for Gate 4 progress/SSE keepalive (default 10s per spec).
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(10);

    public IReadOnlyList<PendingApprovalDto> GetPendingApprovals()
    {
        lock (_queueSync)
        {
            return _pending.Values
                .Select(e => e.ToDto())
                .OrderBy(d => d.CreatedUtc, StringComparer.Ordinal)
                .ToList();
        }
    }

    public async Task<Result<ApprovalDecisionOutcome>> WaitForApprovalAsync(
        ApprovalRequestSpec spec,
        Func<int, string, Task>? onProgressHeartbeat = null,
        CancellationToken ct = default)
    {
        var isOAuth = string.Equals(spec.Tool, "oauth_authorize", StringComparison.OrdinalIgnoreCase);
        var timeoutSeconds = spec.OverrideTimeoutSeconds
            ?? (isOAuth ? options.Value.OAuth.AuthorizeTimeoutSeconds : options.Value.ApprovalTimeoutSeconds);
        timeoutSeconds = Math.Max(1, timeoutSeconds);

        var createdUtc = DateTime.UtcNow;
        var expiresUtc = createdUtc.AddSeconds(timeoutSeconds);
        var id = (isOAuth ? "oa_" : "ap_") + Guid.NewGuid().ToString("N")[..12];

        var entry = new PendingEntry(
            Id: id,
            IsOAuth: isOAuth,
            Spec: spec,
            CreatedUtc: createdUtc,
            ExpiresUtc: expiresUtc,
            TimeoutSeconds: timeoutSeconds);

        lock (_queueSync)
        {
            if (isOAuth)
            {
                var oauthPendingCount = _pending.Values.Count(p => p.IsOAuth);
                var maxOAuth = Math.Max(1, options.Value.OAuth.MaxPendingOAuthApprovals);
                if (oauthPendingCount >= maxOAuth)
                {
                    return Result<ApprovalDecisionOutcome>.Failure(
                        HaspraErrorCodes.ApprovalQueueFull,
                        gate: 4,
                        message: $"Pending OAuth approval queue is full ({maxOAuth}/{maxOAuth}). Retry shortly.",
                        retryable: true);
                }
            }
            else
            {
                var regularPendingCount = _pending.Values.Count(p => !p.IsOAuth);
                var maxRegular = Math.Max(1, options.Value.MaxPendingApprovals);
                if (regularPendingCount >= maxRegular)
                {
                    return Result<ApprovalDecisionOutcome>.Failure(
                        HaspraErrorCodes.ApprovalQueueFull,
                        gate: 4,
                        message: $"Manual approval queue is full ({maxRegular}/{maxRegular}). Retry after pending approvals are resolved.",
                        retryable: true);
                }
            }

            _pending[id] = entry;
        }

        await SafeBroadcastAsync("pending_approval", entry.ToDto(), CancellationToken.None).ConfigureAwait(false);

        using var heartbeatCts = new CancellationTokenSource();
        var heartbeatTask = RunHeartbeatLoopAsync(entry, onProgressHeartbeat, heartbeatCts.Token);

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        using var clientReg = ct.Register(() =>
        {
            if (TryFinalizePending(id, out var removed))
            {
                removed.Completion.TrySetResult(Result<ApprovalDecisionOutcome>.Failure(
                    HaspraErrorCodes.ClientDisconnected,
                    gate: 4,
                    message: "Client disconnected while waiting for Gate 4 approval; approval card cancelled.",
                    retryable: false));
                _ = SafeBroadcastAsync(
                    "approval_resolved",
                    new { id, decision = "cancelled", reason = "Client disconnected" },
                    CancellationToken.None);
            }
        });

        using var timeoutReg = timeoutCts.Token.Register(() =>
        {
            if (TryFinalizePending(id, out var removed))
            {
                removed.Completion.TrySetResult(Result<ApprovalDecisionOutcome>.Failure(
                    HaspraErrorCodes.ApprovalTimeout,
                    gate: 4,
                    message: $"Approval request '{id}' timed out after {timeoutSeconds}s (fail-closed auto-reject).",
                    retryable: true));
                _ = SafeBroadcastAsync(
                    "approval_resolved",
                    new { id, decision = "timeout", reason = $"Timed out after {timeoutSeconds}s" },
                    CancellationToken.None);
            }
        });

        try
        {
            return await entry.Completion.Task.ConfigureAwait(false);
        }
        finally
        {
            await heartbeatCts.CancelAsync().ConfigureAwait(false);
            try { await heartbeatTask.ConfigureAwait(false); } catch { }
        }
    }

    public async Task<Result<ApprovalResolveResponse>> ResolveAsync(
        string id,
        string decision,
        string? sessionScope = null,
        string? reason = null,
        CancellationToken ct = default)
    {
        var normalizedDecision = (decision ?? string.Empty).Trim().ToLowerInvariant();
        if (normalizedDecision is not ("once" or "session" or "reject"))
        {
            return Result<ApprovalResolveResponse>.Failure(
                HaspraErrorCodes.ValidationFailed,
                gate: 1,
                message: $"Unsupported approval decision '{decision}'. Allowed: once, session, reject.");
        }

        PendingEntry? target;
        lock (_queueSync)
        {
            if (!_pending.TryGetValue(id, out target))
            {
                if (_finalizedSet.Contains(id))
                {
                    return Result<ApprovalResolveResponse>.Failure(
                        HaspraErrorCodes.ApprovalAlreadyResolved,
                        gate: 4,
                        message: $"Approval '{id}' has already been resolved or expired.");
                }

                return Result<ApprovalResolveResponse>.Failure(
                    HaspraErrorCodes.ApprovalNotFound,
                    gate: 4,
                    message: $"Approval '{id}' was not found.");
            }
        }

        // Validate session-approval eligibility BEFORE dequeuing so invalid resolve calls don't destroy the pending card
        string? resolvedScope = null;
        string? resolvedScopeLabel = null;
        if (normalizedDecision == "session")
        {
            if (target.IsOAuth)
            {
                return Result<ApprovalResolveResponse>.Failure(
                    HaspraErrorCodes.ValidationFailed,
                    gate: 4,
                    message: "OAuth authorization approvals do not support 'Approve for Session'.");
            }

            if (target.Spec.SessionScopeOptions.Count == 0)
            {
                return Result<ApprovalResolveResponse>.Failure(
                    HaspraErrorCodes.ValidationFailed,
                    gate: 4,
                    message: "This action does not allow 'Approve for Session' (for example, delete operations require manual approval).");
            }

            if (string.IsNullOrWhiteSpace(sessionScope))
            {
                resolvedScope = target.Spec.SessionScopeOptions[0].Scope;
                resolvedScopeLabel = target.Spec.SessionScopeOptions[0].Label;
            }
            else
            {
                var candidate = sessionScope.Trim();
                if (!SessionRuleStore.IsValidPattern(target.Spec.Tool, candidate))
                {
                    return Result<ApprovalResolveResponse>.Failure(
                        HaspraErrorCodes.ValidationFailed,
                        gate: 1,
                        message: $"Invalid sessionScope '{sessionScope}' for tool '{target.Spec.Tool}'.");
                }

                var opt = target.Spec.SessionScopeOptions.FirstOrDefault(o =>
                    string.Equals(o.Scope, candidate, StringComparison.OrdinalIgnoreCase));
                resolvedScope = opt?.Scope ?? candidate;
                resolvedScopeLabel = opt?.Label ?? candidate;
            }
        }

        if (!TryFinalizePending(id, out var finalized))
        {
            return Result<ApprovalResolveResponse>.Failure(
                HaspraErrorCodes.ApprovalAlreadyResolved,
                gate: 4,
                message: $"Approval '{id}' has already been resolved or expired.");
        }

        if (normalizedDecision == "reject")
        {
            var rejectReason = string.IsNullOrWhiteSpace(reason) ? "Rejected by user." : reason.Trim();
            finalized.Completion.TrySetResult(Result<ApprovalDecisionOutcome>.Failure(
                HaspraErrorCodes.ApprovalRejected,
                gate: 4,
                message: rejectReason,
                retryable: false));

            await SafeBroadcastAsync(
                "approval_resolved",
                new { id, decision = "reject", reason = rejectReason },
                ct).ConfigureAwait(false);

            return Result<ApprovalResolveResponse>.Success(new ApprovalResolveResponse(id, "rejected"));
        }

        SessionRuleDto? createdRule = null;
        if (normalizedDecision == "session")
        {
            createdRule = await sessionRuleStore.AddRuleAsync(
                finalized.Spec.Tool,
                finalized.Spec.Workspace,
                resolvedScope!,
                resolvedScopeLabel!,
                ct).ConfigureAwait(false);
        }

        finalized.Completion.TrySetResult(Result<ApprovalDecisionOutcome>.Success(new ApprovalDecisionOutcome(
            ApprovalId: id,
            Decision: normalizedDecision,
            SessionScope: resolvedScope,
            Reason: reason,
            CreatedSessionRule: createdRule)));

        await SafeBroadcastAsync(
            "approval_resolved",
            new { id, decision = normalizedDecision, reason },
            ct).ConfigureAwait(false);

        return Result<ApprovalResolveResponse>.Success(new ApprovalResolveResponse(id, normalizedDecision == "session" ? "session_approved" : "approved"));
    }

    public async Task RejectAllPendingAsync(string reason, CancellationToken ct = default)
    {
        List<PendingEntry> drained;
        lock (_queueSync)
        {
            drained = _pending.Values.ToList();
            _pending.Clear();
            foreach (var entry in drained)
            {
                RecordFinalizedLocked(entry.Id);
            }
        }

        var msg = string.IsNullOrWhiteSpace(reason) ? "Haspra server shutting down." : reason.Trim();
        foreach (var entry in drained)
        {
            entry.Completion.TrySetResult(Result<ApprovalDecisionOutcome>.Failure(
                HaspraErrorCodes.ApprovalRejected,
                gate: 4,
                message: msg,
                retryable: true));

            await SafeBroadcastAsync(
                "approval_resolved",
                new { id = entry.Id, decision = "cancelled", reason = msg },
                ct).ConfigureAwait(false);
        }
    }

    private async Task RunHeartbeatLoopAsync(
        PendingEntry entry,
        Func<int, string, Task>? onProgressHeartbeat,
        CancellationToken ct)
    {
        var interval = HeartbeatInterval <= TimeSpan.Zero ? TimeSpan.FromSeconds(10) : HeartbeatInterval;
        try
        {
            using var timer = new PeriodicTimer(interval);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (entry.Completion.Task.IsCompleted)
                {
                    break;
                }

                var now = DateTime.UtcNow;
                entry.LastHeartbeatUtc = now;
                var elapsedSec = Math.Max(1, (int)Math.Round((now - entry.CreatedUtc).TotalSeconds));

                await SafeBroadcastAsync(
                    "approval_heartbeat",
                    new { id = entry.Id, lastHeartbeatUtc = now.ToString("O") },
                    CancellationToken.None).ConfigureAwait(false);

                if (onProgressHeartbeat is not null)
                {
                    try
                    {
                        await onProgressHeartbeat(
                            elapsedSec,
                            $"Waiting for local approval on 127.0.0.1 ({elapsedSec}s/{entry.TimeoutSeconds}s)...").ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        logger.LogDebug(ex, "MCP progress heartbeat callback failed for approval {ApprovalId}.", entry.Id);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private bool TryFinalizePending(string id, out PendingEntry entry)
    {
        lock (_queueSync)
        {
            if (_pending.Remove(id, out entry!))
            {
                RecordFinalizedLocked(id);
                return true;
            }
        }

        entry = null!;
        return false;
    }

    private void RecordFinalizedLocked(string id)
    {
        if (_finalizedSet.Add(id))
        {
            _finalizedOrder.Enqueue(id);
            while (_finalizedOrder.Count > MaxRememberedFinalizedIds)
            {
                var oldest = _finalizedOrder.Dequeue();
                _finalizedSet.Remove(oldest);
            }
        }
    }

    private async Task SafeBroadcastAsync(string eventName, object payload, CancellationToken ct)
    {
        try
        {
            await broadcaster.PublishAsync(eventName, payload, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to broadcast SSE event {EventName} from ApprovalGateService.", eventName);
        }
    }

    private sealed class PendingEntry(
        string Id,
        bool IsOAuth,
        ApprovalRequestSpec Spec,
        DateTime CreatedUtc,
        DateTime ExpiresUtc,
        int TimeoutSeconds)
    {
        private DateTime _lastHeartbeatUtc = CreatedUtc;

        public string Id { get; } = Id;
        public bool IsOAuth { get; } = IsOAuth;
        public ApprovalRequestSpec Spec { get; } = Spec;
        public DateTime CreatedUtc { get; } = CreatedUtc;
        public DateTime ExpiresUtc { get; } = ExpiresUtc;
        public int TimeoutSeconds { get; } = TimeoutSeconds;
        public TaskCompletionSource<Result<ApprovalDecisionOutcome>> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public DateTime LastHeartbeatUtc
        {
            get => _lastHeartbeatUtc;
            set => _lastHeartbeatUtc = value;
        }

        public PendingApprovalDto ToDto() => new(
            Id: Id,
            RequestId: Spec.RequestId,
            Tool: Spec.Tool,
            Workspace: Spec.Workspace,
            Branch: Spec.Branch,
            CreatedUtc: CreatedUtc.ToString("O"),
            ExpiresUtc: ExpiresUtc.ToString("O"),
            TimeoutSeconds: TimeoutSeconds,
            LastHeartbeatUtc: LastHeartbeatUtc.ToString("O"),
            HighRisk: Spec.HighRisk,
            HighRiskReason: Spec.HighRiskReason,
            SessionScopeOptions: Spec.SessionScopeOptions,
            EditPayload: Spec.EditPayload,
            CheckPayload: Spec.CheckPayload,
            OAuthPayload: Spec.OAuthPayload);
    }
}
