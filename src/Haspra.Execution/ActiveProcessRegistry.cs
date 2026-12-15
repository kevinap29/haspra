using System.Collections.Concurrent;
using System.Diagnostics;
using Haspra.Core.Common;
using Microsoft.Extensions.Logging;

namespace Haspra.Execution;

public sealed class ActiveProcessRegistry(
    IHaspraEventBroadcaster broadcaster,
    ILogger<ActiveProcessRegistry> logger) : IActiveProcessRegistry
{
    private static readonly TimeSpan TailBroadcastMinInterval = TimeSpan.FromMilliseconds(150);
    private readonly ConcurrentDictionary<int, ManagedProcessEntry> _entries = new();

    public IReadOnlyList<ActiveProcessDto> GetActiveProcesses() =>
        _entries.Values
            .Select(e => e.ToDto())
            .OrderBy(p => p.StartedUtc, StringComparer.Ordinal)
            .ToList();

    public bool TryGet(int pid, out ActiveProcessDto? process)
    {
        if (_entries.TryGetValue(pid, out var entry))
        {
            process = entry.ToDto();
            return true;
        }

        process = null;
        return false;
    }

    public async Task<Result<ActiveProcessDto>> KillProcessAsync(int pid, CancellationToken ct = default)
    {
        if (!_entries.TryGetValue(pid, out var entry))
        {
            return Result<ActiveProcessDto>.Failure(
                "PROCESS_NOT_FOUND",
                5,
                $"Active process with PID {pid} was not found.");
        }

        entry.MarkKilledByUser();
        try
        {
            entry.KillCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        entry.Guard.TerminateTree(entry.Process);

        _entries.TryRemove(pid, out _);
        var snapshot = entry.CompleteAndSnapshot(exitCode: -1, killedByUser: true);
        if (snapshot is not null)
        {
            await SafeBroadcastAsync(snapshot, ct).ConfigureAwait(false);
            return Result<ActiveProcessDto>.Success(snapshot);
        }

        return Result<ActiveProcessDto>.Success(entry.ToDto());
    }

    public async Task KillAllAsync(CancellationToken ct = default)
    {
        var pids = _entries.Keys.ToList();
        foreach (var pid in pids)
        {
            try
            {
                await KillProcessAsync(pid, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Error killing active process PID {Pid} during shutdown.", pid);
            }
        }
    }

    internal async Task<ManagedProcessEntry> RegisterAsync(
        int pid,
        string requestId,
        string workspace,
        string commandSummary,
        string processGuard,
        Process process,
        IProcessGuard guard,
        CancellationTokenSource killCts,
        int maxTailLines)
    {
        var entry = new ManagedProcessEntry(
            pid,
            requestId,
            workspace,
            commandSummary,
            processGuard,
            process,
            guard,
            killCts,
            Math.Max(1, maxTailLines));

        _entries[pid] = entry;
        await SafeBroadcastAsync(entry.ToDto(), CancellationToken.None).ConfigureAwait(false);
        return entry;
    }

    internal async Task AppendTailLineAsync(ManagedProcessEntry entry, string redactedLine)
    {
        var shouldBroadcast = entry.AppendTailLine(redactedLine, TailBroadcastMinInterval);
        if (shouldBroadcast)
        {
            await SafeBroadcastAsync(entry.ToDto(), CancellationToken.None).ConfigureAwait(false);
        }
    }

    internal async Task CompleteAsync(ManagedProcessEntry entry, int exitCode, bool killedByUser)
    {
        _entries.TryRemove(entry.Pid, out _);
        var snapshot = entry.CompleteAndSnapshot(exitCode, killedByUser);
        if (snapshot is not null)
        {
            await SafeBroadcastAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task SafeBroadcastAsync(ActiveProcessDto dto, CancellationToken ct)
    {
        try
        {
            await broadcaster.PublishAsync("process_state", dto, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to broadcast process_state for PID {Pid}.", dto.Pid);
        }
    }

    internal sealed class ManagedProcessEntry(
        int pid,
        string requestId,
        string workspace,
        string commandSummary,
        string processGuard,
        Process process,
        IProcessGuard guard,
        CancellationTokenSource killCts,
        int maxTailLines)
    {
        private readonly object _sync = new();
        private readonly Queue<string> _tailLines = new();
        private DateTime _lastBroadcastUtc = DateTime.MinValue;
        private string _status = "running";
        private int? _exitCode;
        private bool _completed;
        private volatile bool _killedByUser;

        public int Pid { get; } = pid;
        public string RequestId { get; } = requestId;
        public string Workspace { get; } = workspace;
        public string CommandSummary { get; } = commandSummary;
        public string ProcessGuard { get; } = processGuard;
        public string StartedUtc { get; } = DateTime.UtcNow.ToString("O");
        public Process Process { get; } = process;
        public IProcessGuard Guard { get; } = guard;
        public CancellationTokenSource KillCts { get; } = killCts;

        public bool KilledByUser => _killedByUser;

        public void MarkKilledByUser() => _killedByUser = true;

        public bool AppendTailLine(string line, TimeSpan minInterval)
        {
            lock (_sync)
            {
                if (_completed) return false;
                if (_tailLines.Count >= maxTailLines)
                {
                    _tailLines.Dequeue();
                }

                _tailLines.Enqueue(line);
                var now = DateTime.UtcNow;
                if (now - _lastBroadcastUtc >= minInterval)
                {
                    _lastBroadcastUtc = now;
                    return true;
                }

                return false;
            }
        }

        public ActiveProcessDto? CompleteAndSnapshot(int exitCode, bool killedByUser)
        {
            lock (_sync)
            {
                if (_completed) return null;
                _completed = true;
                if (killedByUser) _killedByUser = true;
                _status = _killedByUser ? "killed" : "exited";
                _exitCode = exitCode;
                return BuildDtoLocked();
            }
        }

        public ActiveProcessDto ToDto()
        {
            lock (_sync)
            {
                return BuildDtoLocked();
            }
        }

        private ActiveProcessDto BuildDtoLocked() => new(
            Pid: Pid,
            RequestId: RequestId,
            Workspace: Workspace,
            CommandSummary: CommandSummary,
            ProcessGuard: ProcessGuard,
            StartedUtc: StartedUtc,
            Status: _status,
            ExitCode: _exitCode,
            TailLines: _tailLines.ToArray());
    }
}
