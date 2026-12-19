using System.ComponentModel;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Haspra.Core.Features.Approvals;

public sealed class LoopBreaker(
    ISystemControlState controlState,
    ISessionRuleStore sessionRuleStore,
    IOptions<HaspraOptions> options,
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IOutputRedactor outputRedactor,
    IHaspraEventBroadcaster broadcaster,
    ILogger<LoopBreaker> logger) : ILoopBreaker
{
    private static readonly TimeSpan WindowDuration = TimeSpan.FromSeconds(60);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly object _sync = new();
    private readonly Queue<DateTime> _mutationWindow = new();
    private readonly Dictionary<string, int> _consecutiveFailuresByKey = new(StringComparer.Ordinal);

    private bool _triggered;
    private string? _reason;
    private string? _lastFailedCommand;

    [EditorBrowsable(EditorBrowsableState.Never)]
    public Func<DateTime> UtcNowProvider { get; set; } = static () => DateTime.UtcNow;

    public LoopBreakerStatusDto GetStatus()
    {
        lock (_sync)
        {
            PruneWindowLocked(UtcNowProvider());
            return BuildStatusLocked();
        }
    }

    public SystemModeDto GetSystemModeSnapshot()
    {
        lock (_sync)
        {
            PruneWindowLocked(UtcNowProvider());
            return new SystemModeDto(
                AutoApproveMode: controlState.AutoApproveMode,
                IsPaused: controlState.IsPaused,
                LoopBreaker: BuildStatusLocked());
        }
    }

    public async Task<LoopBreakerCheckResult> RecordMutationAttemptAsync(
        string workspaceAlias,
        string tool,
        string normalizedActionKey,
        CancellationToken ct = default)
    {
        var now = UtcNowProvider();
        var maxPerMinute = Math.Max(1, options.Value.LoopBreaker.MaxMutationsPerMinute);

        bool justTripped = false;
        string? tripReason = null;
        LoopBreakerStatusDto status;
        SystemModeDto? modeSnapshot = null;

        lock (_sync)
        {
            PruneWindowLocked(now);
            _mutationWindow.Enqueue(now);

            var count = _mutationWindow.Count;
            var autoApproveActive = !string.Equals(controlState.AutoApproveMode, "off", StringComparison.OrdinalIgnoreCase);
            var hasActiveFastPath = autoApproveActive || sessionRuleStore.GetRules().Count > 0;

            if (count > maxPerMinute && hasActiveFastPath && (!_triggered || autoApproveActive))
            {
                justTripped = true;
                tripReason = $"Auto-Approve disabled by Loop Breaker: mutation rate exceeded {maxPerMinute}/60s ({count} mutations in window).";
                _triggered = true;
                _reason = tripReason;
                controlState.SetAutoApproveMode("off");
                modeSnapshot = new SystemModeDto(
                    AutoApproveMode: controlState.AutoApproveMode,
                    IsPaused: controlState.IsPaused,
                    LoopBreaker: BuildStatusLocked());
            }

            status = BuildStatusLocked();
        }

        if (justTripped && modeSnapshot is not null)
        {
            await EmitTripSideEffectsAsync(workspaceAlias, tool, normalizedActionKey, tripReason!, modeSnapshot, ct)
                .ConfigureAwait(false);
        }

        return new LoopBreakerCheckResult(justTripped, tripReason, status);
    }

    public async Task<LoopBreakerCheckResult> RecordActionOutcomeAsync(
        string workspaceAlias,
        string tool,
        string normalizedActionKey,
        bool succeeded,
        string commandLabel,
        CancellationToken ct = default)
    {
        var key = BuildActionCompositeKey(workspaceAlias, tool, normalizedActionKey);
        var maxFailures = Math.Max(1, options.Value.LoopBreaker.MaxConsecutiveFailures);

        bool justTripped = false;
        string? tripReason = null;
        LoopBreakerStatusDto status;
        SystemModeDto? modeSnapshot = null;

        lock (_sync)
        {
            PruneWindowLocked(UtcNowProvider());

            if (succeeded)
            {
                _consecutiveFailuresByKey.Remove(key);
                if (_consecutiveFailuresByKey.Count == 0)
                {
                    _lastFailedCommand = null;
                }
            }
            else
            {
                var nextCount = _consecutiveFailuresByKey.TryGetValue(key, out var existing) ? existing + 1 : 1;
                _consecutiveFailuresByKey[key] = nextCount;
                _lastFailedCommand = outputRedactor.Redact(commandLabel);

                var autoApproveActive = !string.Equals(controlState.AutoApproveMode, "off", StringComparison.OrdinalIgnoreCase);
                var hasActiveFastPath = autoApproveActive || sessionRuleStore.GetRules().Count > 0;
                if (nextCount >= maxFailures && hasActiveFastPath && (!_triggered || autoApproveActive))
                {
                    justTripped = true;
                    tripReason = $"Auto-Approve disabled by Loop Breaker: {nextCount} consecutive failures on '{_lastFailedCommand}'.";
                    _triggered = true;
                    _reason = tripReason;
                    controlState.SetAutoApproveMode("off");
                    modeSnapshot = new SystemModeDto(
                        AutoApproveMode: controlState.AutoApproveMode,
                        IsPaused: controlState.IsPaused,
                        LoopBreaker: BuildStatusLocked());
                }
            }

            status = BuildStatusLocked();
        }

        if (justTripped && modeSnapshot is not null)
        {
            await EmitTripSideEffectsAsync(workspaceAlias, tool, commandLabel, tripReason!, modeSnapshot, ct)
                .ConfigureAwait(false);
        }

        return new LoopBreakerCheckResult(justTripped, tripReason, status);
    }

    public void ResetOnModeChange()
    {
        lock (_sync)
        {
            _triggered = false;
            _reason = null;
            _consecutiveFailuresByKey.Clear();
            _lastFailedCommand = null;
        }
    }

    public async Task<SystemModeDto> DismissAsync(CancellationToken ct = default)
    {
        SystemModeDto snapshot;
        lock (_sync)
        {
            PruneWindowLocked(UtcNowProvider());
            _triggered = false;
            _reason = null;
            _consecutiveFailuresByKey.Clear();
            _lastFailedCommand = null;
            snapshot = new SystemModeDto(
                AutoApproveMode: controlState.AutoApproveMode,
                IsPaused: controlState.IsPaused,
                LoopBreaker: BuildStatusLocked());
        }

        await SafeBroadcastAsync("mode_changed", snapshot, ct).ConfigureAwait(false);
        return snapshot;
    }

    private void PruneWindowLocked(DateTime nowUtc)
    {
        var cutoff = nowUtc - WindowDuration;
        while (_mutationWindow.Count > 0 && _mutationWindow.Peek() < cutoff)
        {
            _mutationWindow.Dequeue();
        }
    }

    private LoopBreakerStatusDto BuildStatusLocked()
    {
        var maxConsecutive = _consecutiveFailuresByKey.Count == 0
            ? 0
            : _consecutiveFailuresByKey.Values.Max();

        return new LoopBreakerStatusDto(
            Triggered: _triggered,
            Reason: _reason,
            MutationsInWindow: _mutationWindow.Count,
            MaxMutationsPerMinute: options.Value.LoopBreaker.MaxMutationsPerMinute,
            ConsecutiveFailures: maxConsecutive,
            MaxConsecutiveFailures: options.Value.LoopBreaker.MaxConsecutiveFailures,
            LastFailedCommand: _lastFailedCommand);
    }

    private async Task EmitTripSideEffectsAsync(
        string workspaceAlias,
        string tool,
        string commandLabel,
        string tripReason,
        SystemModeDto modeSnapshot,
        CancellationToken ct)
    {
        var redactedReason = outputRedactor.Redact(tripReason);
        logger.LogWarning("LoopBreaker tripped on workspace={Workspace} tool={Tool}: {Reason}",
            workspaceAlias, tool, redactedReason);

        await SafeBroadcastAsync("mode_changed", modeSnapshot, ct).ConfigureAwait(false);

        var id = Guid.NewGuid().ToString("N");
        var timestampUtc = DateTime.UtcNow.ToString("O");
        var requestId = Guid.NewGuid().ToString("N")[..12];
        var ws = string.IsNullOrWhiteSpace(workspaceAlias) ? "global" : workspaceAlias;
        var redactedCmd = outputRedactor.Redact(commandLabel);

        var details = new AuditEntryDetailsDto(
            DecisionReason: redactedReason,
            Command: redactedCmd);
        var detailsJson = outputRedactor.Redact(JsonSerializer.Serialize(details, JsonOptions));

        var entity = new AuditEntryEntity
        {
            Id = id,
            TimestampUtc = timestampUtc,
            RequestId = requestId,
            Tool = tool,
            Workspace = ws,
            Decision = "BLOCKED",
            Gate = 3,
            ErrorCode = HaspraErrorCodes.LoopBreakerTripped,
            DurationMs = 0,
            Summary = redactedReason,
            DetailsJson = detailsJson
        };

        var dto = new AuditEntryDto(
            Id: id,
            TimestampUtc: timestampUtc,
            RequestId: requestId,
            Tool: tool,
            Workspace: ws,
            Decision: "BLOCKED",
            Gate: 3,
            ErrorCode: HaspraErrorCodes.LoopBreakerTripped,
            DurationMs: 0,
            Summary: redactedReason,
            Details: details);

        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            db.AuditEntries.Add(entity);
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            await SafeBroadcastAsync("audit_entry", dto, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var baseEx = ex.GetBaseException();
            logger.LogError(
                "Failed to persist LOOP_BREAKER_TRIPPED audit entry ({ExceptionType}): {SafeMessage}",
                baseEx.GetType().Name,
                outputRedactor.Redact(baseEx.Message));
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
            var baseEx = ex.GetBaseException();
            logger.LogDebug(
                "Failed to broadcast SSE event {EventName} from LoopBreaker ({ExceptionType}): {SafeMessage}",
                eventName,
                baseEx.GetType().Name,
                outputRedactor.Redact(baseEx.Message));
        }
    }

    private static string BuildActionCompositeKey(string workspaceAlias, string tool, string normalizedActionKey) =>
        $"{(workspaceAlias ?? string.Empty).Trim().ToLowerInvariant()}|{(tool ?? string.Empty).Trim().ToLowerInvariant()}|{(normalizedActionKey ?? string.Empty).Trim()}";
}
