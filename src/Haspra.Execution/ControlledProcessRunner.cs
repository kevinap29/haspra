using System.Diagnostics;
using System.Text;
using Haspra.Core.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Haspra.Execution;

public sealed class ControlledProcessRunner : IControlledProcessRunner
{
    private readonly IOptions<HaspraOptions> _options;
    private readonly IProcessGuardFactory _guardFactory;
    private readonly ActiveProcessRegistry _registry;
    private readonly IOutputRedactor _outputRedactor;
    private readonly ISpillCacheStore _spillCacheStore;
    private readonly ILogger<ControlledProcessRunner> _logger;
    private readonly SemaphoreSlim _concurrencyGate;
    private readonly int _maxConcurrent;

    public ControlledProcessRunner(
        IOptions<HaspraOptions> options,
        IProcessGuardFactory guardFactory,
        ActiveProcessRegistry registry,
        IOutputRedactor outputRedactor,
        ISpillCacheStore spillCacheStore,
        ILogger<ControlledProcessRunner> logger)
    {
        _options = options;
        _guardFactory = guardFactory;
        _registry = registry;
        _outputRedactor = outputRedactor;
        _spillCacheStore = spillCacheStore;
        _logger = logger;
        _maxConcurrent = Math.Max(1, options.Value.RunChecks.MaxConcurrentProcesses);
        _concurrencyGate = new SemaphoreSlim(_maxConcurrent, _maxConcurrent);
    }

    public async Task<Result<ControlledProcessResult>> ExecuteAsync(
        ControlledProcessRequest request,
        CancellationToken ct = default)
    {
        if (!_concurrencyGate.Wait(0))
        {
            return Result<ControlledProcessResult>.Failure(
                HaspraErrorCodes.TooManyConcurrentProcesses,
                5,
                $"Maximum concurrent processes ({_maxConcurrent}) reached. Retry after a running check completes.",
                retryable: true);
        }

        var sw = Stopwatch.StartNew();
        try
        {
            var resolved = ResolveExecutableAndArguments(request.Executable, request.Arguments);
            if (resolved.IsFailure)
            {
                return Result<ControlledProcessResult>.Failure(resolved.Error!);
            }

            var (fileName, arguments) = resolved.Value;
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                WorkingDirectory = request.WorkingDirectory,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            ProcessEnvironmentSanitizer.Sanitize(psi);
            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }

            using var guard = _guardFactory.CreatePerProcessGuard();
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return Result<ControlledProcessResult>.Failure(
                    HaspraErrorCodes.InternalError,
                    5,
                    $"Failed to spawn process '{request.Executable}'.");
            }

            // Immediately close StandardInput so interactive [y/N] prompts never hang until timeout
            try { proc.StandardInput.Close(); } catch { }

            // Bind per-process OS guard (WindowsJobObject on Windows / POSIX ProcessTree on Linux & macOS)
            guard.Attach(proc);

            var runOpts = _options.Value.RunChecks;
            var timeoutSeconds = Math.Clamp(
                request.TimeoutSeconds ?? runOpts.DefaultTimeoutSeconds,
                1,
                runOpts.MaxTimeoutSeconds);

            using var killCts = new CancellationTokenSource();
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token, killCts.Token);

            var entry = await _registry.RegisterAsync(
                proc.Id,
                request.RequestId,
                request.WorkspaceAlias,
                request.CommandSummary,
                guard.GuardKind,
                proc,
                guard,
                killCts,
                runOpts.SseTailLines).ConfigureAwait(false);

            var captureBudget = new SharedCaptureBudget(runOpts.MaxCapturedOutputBytes);
            var stdoutBuilder = new StringBuilder();
            var stderrBuilder = new StringBuilder();

            var stdoutTask = DrainStreamAsync(proc.StandardOutput, stdoutBuilder, captureBudget, entry);
            var stderrTask = DrainStreamAsync(proc.StandardError, stderrBuilder, captureBudget, entry);

            var timedOut = false;
            var killedByUser = false;

            try
            {
                await proc.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                killedByUser = entry.KilledByUser;
                timedOut = !killedByUser && timeoutCts.IsCancellationRequested;
                guard.TerminateTree(proc);

                try
                {
                    using var settleCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await proc.WaitForExitAsync(settleCts.Token).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            try
            {
                await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch
            {
            }

            sw.Stop();

            if (entry.KilledByUser)
            {
                killedByUser = true;
            }

            var exitCode = -1;
            try
            {
                if (proc.HasExited)
                {
                    exitCode = proc.ExitCode;
                }
            }
            catch
            {
            }

            await _registry.CompleteAsync(entry, exitCode, killedByUser).ConfigureAwait(false);

            var redactedStdout = _outputRedactor.Redact(stdoutBuilder.ToString());
            var redactedStderr = _outputRedactor.Redact(stderrBuilder.ToString());

            var maxInlineBytes = _options.Value.SpillCache.MaxInlineBytes;
            var totalRawBytes = Encoding.UTF8.GetByteCount(redactedStdout) + Encoding.UTF8.GetByteCount(redactedStderr);
            var truncated = captureBudget.WasTruncated;
            string? spillId = null;

            if (totalRawBytes > maxInlineBytes || captureBudget.WasTruncated)
            {
                var combinedForSpill = BuildCombinedSpillPayload(redactedStdout, redactedStderr);
                if (Encoding.UTF8.GetByteCount(combinedForSpill) > maxInlineBytes)
                {
                    var spillRes = await _spillCacheStore.ApplyBudgetAsync(combinedForSpill, CancellationToken.None)
                        .ConfigureAwait(false);
                    spillId = spillRes.SpillId;
                }

                truncated = true;
                (redactedStdout, redactedStderr) = AllocateInlineBudget(redactedStdout, redactedStderr, maxInlineBytes);
            }

            return Result<ControlledProcessResult>.Success(new ControlledProcessResult(
                ExitCode: exitCode,
                TimedOut: timedOut,
                KilledByUser: killedByUser,
                DurationMs: sw.ElapsedMilliseconds,
                Stdout: redactedStdout,
                Stderr: redactedStderr,
                Truncated: truncated,
                SpillId: spillId,
                RawBytes: totalRawBytes));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var baseEx = ex.GetBaseException();
            var safeMessage = _outputRedactor.Redact(baseEx.Message);
            _logger.LogError(
                "ControlledProcessRunner failed to execute '{Executable}' ({ExceptionType}): {SafeMessage}",
                request.Executable,
                baseEx.GetType().Name,
                safeMessage);
            return Result<ControlledProcessResult>.Failure(
                HaspraErrorCodes.InternalError,
                5,
                $"Failed to execute '{request.Executable}': {safeMessage}");
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }

    public static Result<(string FileName, IReadOnlyList<string> Arguments)> ResolveExecutableAndArguments(
        string executable,
        IReadOnlyList<string> arguments,
        bool? isWindowsOverride = null,
        string? pathEnvOverride = null)
    {
        var isWindows = isWindowsOverride ?? OperatingSystem.IsWindows();
        if (isWindows && executable.Equals("npm", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryResolveWindowsNpmCli(out var nodeExe, out var npmCliJs, pathEnvOverride))
            {
                return Result<(string, IReadOnlyList<string>)>.Failure(
                    HaspraErrorCodes.InternalError,
                    5,
                    "Unable to resolve node.exe and npm-cli.js on Windows (direct cmd.exe / npm.cmd execution is forbidden for BatBadBut protection).");
            }

            var wrappedArgs = new List<string>(arguments.Count + 1) { npmCliJs };
            wrappedArgs.AddRange(arguments);
            return Result<(string, IReadOnlyList<string>)>.Success((nodeExe, wrappedArgs));
        }

        if (executable.Equals("git", StringComparison.OrdinalIgnoreCase) ||
            executable.Equals("git.exe", StringComparison.OrdinalIgnoreCase))
        {
            return Result<(string, IReadOnlyList<string>)>.Success(
                (executable, GitContextService.BuildSafeGitArguments(arguments)));
        }

        return Result<(string, IReadOnlyList<string>)>.Success((executable, arguments));
    }

    public static bool TryResolveWindowsNpmCli(
        out string nodeExePath,
        out string npmCliJsPath,
        string? pathEnvOverride = null)
    {
        nodeExePath = string.Empty;
        npmCliJsPath = string.Empty;

        var pathEnv = pathEnvOverride ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var sep = pathEnv.Contains(';') ? ';' : Path.PathSeparator;
        var dirs = pathEnv.Split(sep, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        if (pathEnvOverride is null)
        {
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrWhiteSpace(pf))
            {
                dirs.Add(Path.Combine(pf, "nodejs"));
            }
        }

        string? foundNode = null;
        string? foundNpmCli = null;

        foreach (var dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;

            var candidateNode = Path.Combine(dir, "node.exe");
            if (foundNode is null && File.Exists(candidateNode))
            {
                foundNode = Path.GetFullPath(candidateNode);
            }

            var candidateCli = Path.Combine(dir, "node_modules", "npm", "bin", "npm-cli.js");
            if (File.Exists(candidateCli))
            {
                foundNpmCli ??= Path.GetFullPath(candidateCli);
                if (File.Exists(candidateNode))
                {
                    nodeExePath = Path.GetFullPath(candidateNode);
                    npmCliJsPath = Path.GetFullPath(candidateCli);
                    return true;
                }
            }
        }

        if (foundNode is not null && foundNpmCli is not null)
        {
            nodeExePath = foundNode;
            npmCliJsPath = foundNpmCli;
            return true;
        }

        return false;
    }

    private async Task DrainStreamAsync(
        StreamReader reader,
        StringBuilder target,
        SharedCaptureBudget budget,
        ActiveProcessRegistry.ManagedProcessEntry entry)
    {
        const int maxTailLineChars = 2048;
        var charBuffer = new char[4096];
        var tailLineBuilder = new StringBuilder();
        var tailLineTruncated = false;

        try
        {
            while (true)
            {
                var read = await reader.ReadAsync(charBuffer, 0, charBuffer.Length).ConfigureAwait(false);
                if (read == 0) break;

                var chunkBytes = Encoding.UTF8.GetByteCount(charBuffer, 0, read);
                var granted = budget.ReserveUpTo(chunkBytes);
                if (granted > 0)
                {
                    if (granted >= chunkBytes)
                    {
                        target.Append(charBuffer, 0, read);
                    }
                    else
                    {
                        target.Append(SpillCacheStore.TruncateUtf8Safe(new string(charBuffer, 0, read), (int)granted));
                    }
                }

                for (var i = 0; i < read; i++)
                {
                    var ch = charBuffer[i];
                    if (ch == '\r') continue;
                    if (ch == '\n')
                    {
                        if (tailLineTruncated)
                        {
                            tailLineBuilder.Append("…[truncated]");
                        }

                        var redactedTail = _outputRedactor.Redact(tailLineBuilder.ToString());
                        tailLineBuilder.Clear();
                        tailLineTruncated = false;
                        await _registry.AppendTailLineAsync(entry, redactedTail).ConfigureAwait(false);
                    }
                    else if (tailLineBuilder.Length < maxTailLineChars)
                    {
                        tailLineBuilder.Append(ch);
                    }
                    else
                    {
                        tailLineTruncated = true;
                    }
                }
            }

            if (tailLineBuilder.Length > 0)
            {
                if (tailLineTruncated)
                {
                    tailLineBuilder.Append("…[truncated]");
                }

                var redactedTail = _outputRedactor.Redact(tailLineBuilder.ToString());
                await _registry.AppendTailLineAsync(entry, redactedTail).ConfigureAwait(false);
            }
        }
        catch
        {
        }
    }

    private static string BuildCombinedSpillPayload(string stdout, string stderr)
    {
        if (string.IsNullOrEmpty(stderr)) return stdout;
        if (string.IsNullOrEmpty(stdout)) return stderr;
        return $"=== STDOUT ===\n{stdout}\n=== STDERR ===\n{stderr}";
    }

    private static (string Stdout, string Stderr) AllocateInlineBudget(string stdout, string stderr, int maxInlineBytes)
    {
        var stdoutBytes = Encoding.UTF8.GetByteCount(stdout);
        var stderrBytes = Encoding.UTF8.GetByteCount(stderr);
        if (stdoutBytes + stderrBytes <= maxInlineBytes)
        {
            return (stdout, stderr);
        }

        var stderrCap = stderrBytes == 0
            ? 0
            : Math.Min(stderrBytes, Math.Max(1024, maxInlineBytes / 3));
        var stdoutCap = Math.Max(0, maxInlineBytes - stderrCap);

        var trimmedStdout = stdoutBytes > stdoutCap
            ? SpillCacheStore.TruncateHeadTailUtf8Safe(stdout, stdoutCap)
            : stdout;
        var usedStdout = Encoding.UTF8.GetByteCount(trimmedStdout);
        var remainingForStderr = Math.Max(0, maxInlineBytes - usedStdout);
        var trimmedStderr = stderrBytes > remainingForStderr
            ? SpillCacheStore.TruncateUtf8Safe(stderr, remainingForStderr)
            : stderr;

        return (trimmedStdout, trimmedStderr);
    }

    private sealed class SharedCaptureBudget(long maxBytes)
    {
        private long _usedBytes;
        private volatile bool _truncated;

        public bool WasTruncated => _truncated;

        public long ReserveUpTo(long requestedBytes)
        {
            if (requestedBytes <= 0) return 0;
            while (true)
            {
                var current = Volatile.Read(ref _usedBytes);
                var remaining = maxBytes - current;
                if (remaining <= 0)
                {
                    _truncated = true;
                    return 0;
                }

                var grant = Math.Min(requestedBytes, remaining);
                if (Interlocked.CompareExchange(ref _usedBytes, current + grant, current) == current)
                {
                    if (grant < requestedBytes)
                    {
                        _truncated = true;
                    }

                    return grant;
                }
            }
        }
    }
}
