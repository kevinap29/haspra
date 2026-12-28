using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haspra.Core.Common;
using Microsoft.Extensions.Options;

namespace Haspra.Execution;

public sealed record DotnetMauiProjectInfo(string FullPath, string Name, string? WindowsTfm);

public sealed record DotnetDetectionResult(
    string Mode,
    IReadOnlyList<string> SlnFiles,
    IReadOnlyList<string> CsprojFiles,
    IReadOnlyList<string> TestProjects,
    IReadOnlyList<DotnetMauiProjectInfo> MauiProjects,
    IReadOnlyList<string> NonMauiTestProjects);

public sealed record NodeProjectInfo(
    string PackageJsonPath,
    string DirectoryPath,
    string RelativeDir,
    string Name,
    string? CheckScript,
    string? BuildScript,
    string? TestScript,
    bool IsVitest);

/// <summary>
/// Native C# multi-stack deterministic verification runner (<c>preset: "verify_gate"</c>)
/// replacing external Node.js <c>verify-gate.mjs</c> when Haspra runs with the Built-In SDLC Pack.
/// Executes all build/test commands through <see cref="IControlledProcessRunner"/> (preserving Gate 5 OS guards
/// and env sanitization), respects workspace <c>.gitignore</c>, always enforces <c>--no-custom-commands</c>,
/// and runs <see cref="DiffAntiSlopScanner"/> unless <c>--skip-security</c> is set.
/// </summary>
public sealed partial class NativeVerifyGateRunner(
    IControlledProcessRunner processRunner,
    IGitContextService gitContextService,
    IGitIgnoreMatcher gitIgnoreMatcher,
    ISpillCacheStore spillCacheStore,
    IOutputRedactor outputRedactor,
    IOptions<HaspraOptions> options,
    Func<string, bool>? commandAvailableProbe = null) : INativeVerifyGateRunner
{
    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".svelte-kit", "dist", "build",
        "packages", ".vs", ".idea", "TestResults", ".venv", "venv", "__pycache__"
    };

    private readonly Func<string, bool> _isCommandAvailable = commandAvailableProbe ?? DefaultIsCommandAvailable;

    [GeneratedRegex(@"<TargetFrameworkVersion>\s*v4\.", RegexOptions.Compiled | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex LegacyFrameworkRegex();

    [GeneratedRegex(@"<UseMaui>\s*true\s*</UseMaui>", RegexOptions.Compiled | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex UseMauiRegex();

    [GeneratedRegex(@"(net\d+\.\d+-windows[\d.]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex WindowsTfmRegex();

    [GeneratedRegex(@"\bvitest\b", RegexOptions.Compiled | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex VitestRegex();

    [GeneratedRegex(@"test", RegexOptions.Compiled | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex TestNameRegex();

    public async Task<Result<ControlledProcessResult>> ExecuteAsync(
        NativeVerifyGateRequest request,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var rootPath = Path.GetFullPath(request.WorkspaceRootPath);
        if (!Directory.Exists(rootPath))
        {
            return Result<ControlledProcessResult>.Failure(
                HaspraErrorCodes.PathNotFound,
                gate: 2,
                message: $"Verify gate target directory does not exist: '{request.WorkspaceRootPath}'.");
        }

        var runOpts = options.Value.RunChecks;
        var totalTimeoutSeconds = Math.Clamp(
            request.TimeoutSeconds ?? runOpts.DefaultTimeoutSeconds,
            1,
            runOpts.MaxTimeoutSeconds);
        var deadlineUtc = DateTime.UtcNow.AddSeconds(totalTimeoutSeconds);

        using var totalTimeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(totalTimeoutSeconds));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, totalTimeoutCts.Token);

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var summary = new List<string>();
        var failed = false;
        var timedOut = false;
        var killedByUser = false;
        var executedBuildTestSteps = 0;

        int RemainingSeconds() =>
            Math.Max(1, (int)Math.Ceiling((deadlineUtc - DateTime.UtcNow).TotalSeconds));

        async Task<bool> RunStepAsync(
            string stepName,
            string executable,
            IReadOnlyList<string> arguments,
            string workingDirectory)
        {
            executedBuildTestSteps++;
            if (linkedCts.IsCancellationRequested)
            {
                timedOut = totalTimeoutCts.IsCancellationRequested && !ct.IsCancellationRequested;
                failed = true;
                summary.Add($"[FAIL] {stepName} (timed out before start)");
                stderr.AppendLine($"[FAIL] {stepName}: verification deadline exceeded.");
                return false;
            }

            stdout.AppendLine();
            stdout.AppendLine($"[GATE] Running: {stepName} ...");

            var cmdSummary = $"{executable} {string.Join(' ', arguments)}";
            var res = await processRunner.ExecuteAsync(
                new ControlledProcessRequest(
                    RequestId: request.RequestId,
                    WorkspaceAlias: request.WorkspaceAlias,
                    WorkingDirectory: workingDirectory,
                    Executable: executable,
                    Arguments: arguments,
                    CommandSummary: cmdSummary,
                    TimeoutSeconds: RemainingSeconds()),
                linkedCts.Token).ConfigureAwait(false);

            if (res.IsFailure)
            {
                failed = true;
                var errMsg = res.Error?.Message ?? "Execution failed.";
                stderr.AppendLine($"[FAIL] {stepName}: {errMsg}");
                summary.Add($"[FAIL] {stepName}");
                return false;
            }

            var proc = res.Value!;
            if (!string.IsNullOrWhiteSpace(proc.Stdout))
            {
                stdout.AppendLine(proc.Stdout.TrimEnd());
            }

            if (!string.IsNullOrWhiteSpace(proc.Stderr))
            {
                stderr.AppendLine(proc.Stderr.TrimEnd());
            }

            if (proc.KilledByUser)
            {
                killedByUser = true;
                failed = true;
                summary.Add($"[FAIL] {stepName} (killed by user)");
                return false;
            }

            if (proc.TimedOut)
            {
                timedOut = true;
                failed = true;
                summary.Add($"[FAIL] {stepName} (timed out)");
                return false;
            }

            if (proc.ExitCode != 0)
            {
                failed = true;
                stderr.AppendLine($"[FAIL] {stepName} (exit code {proc.ExitCode})");
                summary.Add($"[FAIL] {stepName}");
                return false;
            }

            stdout.AppendLine($"[PASS] {stepName}");
            summary.Add($"[PASS] {stepName}");
            return true;
        }

        // 1. .NET Detection
        var dotnetInfo = DetectDotnetProjects(rootPath, gitIgnoreMatcher);
        if (dotnetInfo.Mode == "legacy")
        {
            summary.Add("[SKIP] MSBuild (.NET Framework legacy detected — run MSBuild locally)");
        }
        else if (dotnetInfo.Mode == "maui")
        {
            if (_isCommandAvailable("dotnet"))
            {
                foreach (var mp in dotnetInfo.MauiProjects)
                {
                    if (string.IsNullOrWhiteSpace(mp.WindowsTfm)) continue;
                    await RunStepAsync(
                        $".NET MAUI Build ({mp.Name} / {mp.WindowsTfm})",
                        "dotnet",
                        ["build", mp.FullPath, "-f", mp.WindowsTfm, "--nologo", "--verbosity", "minimal"],
                        rootPath).ConfigureAwait(false);
                }

                foreach (var tp in dotnetInfo.NonMauiTestProjects)
                {
                    await RunStepAsync(
                        $".NET Test ({Path.GetFileName(tp)})",
                        "dotnet",
                        ["test", tp, "--nologo", "--verbosity", "minimal"],
                        rootPath).ConfigureAwait(false);
                }
            }
            else
            {
                summary.Add("[SKIP] .NET MAUI (dotnet SDK not installed)");
            }
        }
        else if (dotnetInfo.Mode == "modern")
        {
            if (_isCommandAvailable("dotnet"))
            {
                var solutionTargets = SelectSolutionTargets(dotnetInfo.SlnFiles, dotnetInfo.Mode);
                if (solutionTargets.Count > 0)
                {
                    foreach (var sln in solutionTargets)
                    {
                        var slnName = Path.GetFileName(sln);
                        var built = await RunStepAsync(
                            $".NET Build ({slnName})",
                            "dotnet",
                            ["build", sln, "--nologo", "--verbosity", "minimal"],
                            rootPath).ConfigureAwait(false);
                        if (built && dotnetInfo.TestProjects.Count > 0)
                        {
                            await RunStepAsync(
                                $".NET Test ({slnName})",
                                "dotnet",
                                ["test", sln, "--no-build", "--nologo", "--verbosity", "minimal"],
                                rootPath).ConfigureAwait(false);
                        }
                    }
                }
                else
                {
                    var allBuilt = true;
                    foreach (var proj in dotnetInfo.CsprojFiles)
                    {
                        var ok = await RunStepAsync(
                            $".NET Build ({Path.GetFileName(proj)})",
                            "dotnet",
                            ["build", proj, "--nologo", "--verbosity", "minimal"],
                            rootPath).ConfigureAwait(false);
                        if (!ok) allBuilt = false;
                    }

                    if (allBuilt)
                    {
                        foreach (var tp in dotnetInfo.TestProjects)
                        {
                            await RunStepAsync(
                                $".NET Test ({Path.GetFileName(tp)})",
                                "dotnet",
                                ["test", tp, "--no-build", "--nologo", "--verbosity", "minimal"],
                                rootPath).ConfigureAwait(false);
                        }
                    }
                }
            }
            else
            {
                summary.Add("[SKIP] .NET (dotnet SDK not installed)");
            }
        }

        // 2. Node / SvelteKit Detection (monorepo-aware, respects .gitignore)
        var nodeProjects = DetectNodeProjects(rootPath, gitIgnoreMatcher);
        if (nodeProjects.Count > 0)
        {
            if (_isCommandAvailable("npm"))
            {
                foreach (var proj in nodeProjects)
                {
                    var suffix = proj.RelativeDir == "." ? string.Empty : $" ({proj.RelativeDir})";
                    if (!string.IsNullOrWhiteSpace(proj.CheckScript))
                    {
                        await RunStepAsync(
                            $"npm run check{suffix}",
                            "npm",
                            ["run", "check"],
                            proj.DirectoryPath).ConfigureAwait(false);
                    }

                    if (!string.IsNullOrWhiteSpace(proj.BuildScript))
                    {
                        await RunStepAsync(
                            $"npm run build{suffix}",
                            "npm",
                            ["run", "build"],
                            proj.DirectoryPath).ConfigureAwait(false);
                    }

                    if (!string.IsNullOrWhiteSpace(proj.TestScript))
                    {
                        if (proj.IsVitest)
                        {
                            await RunStepAsync(
                                $"npm test (vitest){suffix}",
                                "npm",
                                ["test", "--", "--run"],
                                proj.DirectoryPath).ConfigureAwait(false);
                        }
                        else
                        {
                            await RunStepAsync(
                                $"npm test{suffix}",
                                "npm",
                                ["test"],
                                proj.DirectoryPath).ConfigureAwait(false);
                        }
                    }
                }
            }
            else
            {
                summary.Add("[SKIP] Node/npm (npm not installed)");
            }
        }

        // 3. Python Detection (runs python -B -m pytest -q to avoid __pycache__ pollution)
        if (DetectPythonProject(rootPath))
        {
            if (_isCommandAvailable("python"))
            {
                await RunStepAsync(
                    "Python pytest",
                    "python",
                    ["-B", "-m", "pytest", "-q"],
                    rootPath).ConfigureAwait(false);
            }
            else
            {
                summary.Add("[SKIP] Python pytest (python not installed)");
            }
        }

        // 4. Strictly enforce --no-custom-commands (never execute repo-defined customVerifyCommands)
        if (HasCustomVerifyCommands(rootPath))
        {
            summary.Add("[SKIP] customVerifyCommands (disabled via --no-custom-commands)");
        }

        // 5. Zero-Dep Diff Anti-Slop & Hygiene Scan (unless --skip-security)
        if (!request.SkipSecurity && !linkedCts.IsCancellationRequested)
        {
            stdout.AppendLine();
            stdout.AppendLine("[GATE] Running: Diff Anti-Slop & Hygiene Scan ...");
            var scanReport = await DiffAntiSlopScanner
                .ScanWorkspaceDiffAsync(rootPath, gitContextService, linkedCts.Token)
                .ConfigureAwait(false);

            if (!scanReport.IsGitRepository)
            {
                summary.Add("[SKIP] Diff Anti-Slop Scan (not a Git repository)");
            }
            else
            {
                var blockingWarnings = request.Strict ? scanReport.WarningCount : 0;
                var totalBlocking = scanReport.ErrorCount + blockingWarnings;

                foreach (var f in scanReport.Findings)
                {
                    var loc = f.LineNumber.HasValue ? $"{f.FilePath}:{f.LineNumber.Value}" : f.FilePath;
                    var msg = $"  [{f.Severity}] ({f.Rule}) {loc}: {f.Snippet}";
                    if (string.Equals(f.Severity, "ERROR", StringComparison.Ordinal) || request.Strict)
                    {
                        stderr.AppendLine(msg);
                    }
                    else
                    {
                        stdout.AppendLine(msg);
                    }
                }

                if (totalBlocking > 0)
                {
                    failed = true;
                    summary.Add($"[FAIL] Diff Anti-Slop Scan ({scanReport.ErrorCount} error(s), {scanReport.WarningCount} warning(s))");
                }
                else if (scanReport.WarningCount > 0)
                {
                    summary.Add($"[WARN] Diff Anti-Slop Scan ({scanReport.WarningCount} warning(s); pass --strict to fail)");
                }
                else
                {
                    stdout.AppendLine($"[PASS] Diff Anti-Slop Scan ({scanReport.FilesScanned} file(s), {scanReport.AddedLinesScanned} added line(s) clean)");
                    summary.Add("[PASS] Diff Anti-Slop Scan");
                }
            }
        }
        else if (request.SkipSecurity)
        {
            summary.Add("[SKIP] Diff Anti-Slop Scan (--skip-security)");
        }

        if (executedBuildTestSteps == 0)
        {
            if (request.Strict)
            {
                failed = true;
                summary.Add("[FAIL] No build/test stack detected (--strict)");
                stderr.AppendLine("[FAIL] No supported build/test stack detected under --strict mode.");
            }
            else
            {
                summary.Add("[WARN] No build/test stack detected");
            }
        }

        stdout.AppendLine();
        stdout.AppendLine("========== NATIVE VERIFY GATE SUMMARY ==========");
        foreach (var line in summary)
        {
            stdout.AppendLine(line);
        }
        stdout.AppendLine("================================================");

        sw.Stop();

        var redactedStdout = outputRedactor.Redact(stdout.ToString());
        var redactedStderr = outputRedactor.Redact(stderr.ToString());
        var maxInlineBytes = Math.Max(1024, options.Value.SpillCache.MaxInlineBytes);

        var totalBytes = Encoding.UTF8.GetByteCount(redactedStdout) + Encoding.UTF8.GetByteCount(redactedStderr);
        var truncated = false;
        string? spillId = null;

        if (totalBytes > maxInlineBytes)
        {
            var combined = string.IsNullOrEmpty(redactedStderr)
                ? redactedStdout
                : string.IsNullOrEmpty(redactedStdout)
                    ? redactedStderr
                    : $"=== STDOUT ===\n{redactedStdout}\n=== STDERR ===\n{redactedStderr}";
            var spill = await spillCacheStore.ApplyBudgetAsync(combined, ct).ConfigureAwait(false);
            spillId = spill.SpillId;
            truncated = true;

            var stderrCap = redactedStderr.Length == 0 ? 0 : Math.Min(Encoding.UTF8.GetByteCount(redactedStderr), Math.Max(1024, maxInlineBytes / 3));
            var stdoutCap = Math.Max(0, maxInlineBytes - stderrCap);
            redactedStdout = SpillCacheStore.TruncateHeadTailUtf8Safe(redactedStdout, stdoutCap);
            redactedStderr = SpillCacheStore.TruncateUtf8Safe(redactedStderr, Math.Max(0, maxInlineBytes - Encoding.UTF8.GetByteCount(redactedStdout)));
        }

        return Result<ControlledProcessResult>.Success(new ControlledProcessResult(
            ExitCode: failed ? 1 : 0,
            TimedOut: timedOut,
            KilledByUser: killedByUser,
            DurationMs: sw.ElapsedMilliseconds,
            Stdout: redactedStdout,
            Stderr: redactedStderr,
            Truncated: truncated,
            SpillId: spillId,
            RawBytes: totalBytes));
    }

    public static DotnetDetectionResult DetectDotnetProjects(
        string targetDir,
        IGitIgnoreMatcher? gitIgnoreMatcher = null)
    {
        var resolvedDir = Path.GetFullPath(targetDir);
        var csprojFiles = FindFilesByPredicate(
            resolvedDir,
            (_, name) => name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase),
            maxDepth: 3,
            gitIgnoreMatcher);

        var slnFiles = FindFilesByPredicate(
            resolvedDir,
            (_, name) => name.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
                         name.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase),
            maxDepth: 2,
            gitIgnoreMatcher);

        var isLegacyFramework = false;
        var mauiProjects = new List<DotnetMauiProjectInfo>();
        var mauiPathSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var projPath in csprojFiles)
        {
            string raw;
            try
            {
                raw = File.ReadAllText(projPath, Encoding.UTF8);
            }
            catch
            {
                continue;
            }

            if (LegacyFrameworkRegex().IsMatch(raw))
            {
                isLegacyFramework = true;
            }

            if (UseMauiRegex().IsMatch(raw))
            {
                var tfmMatch = WindowsTfmRegex().Match(raw);
                var windowsTfm = tfmMatch.Success ? tfmMatch.Groups[1].Value : null;
                mauiProjects.Add(new DotnetMauiProjectInfo(projPath, Path.GetFileName(projPath), windowsTfm));
                mauiPathSet.Add(projPath);
            }
        }

        var testProjects = csprojFiles
            .Where(p => TestNameRegex().IsMatch(Path.GetFileName(p)))
            .ToList();
        var nonMauiTestProjects = testProjects
            .Where(p => !mauiPathSet.Contains(p))
            .ToList();

        var mode = "none";
        if (csprojFiles.Count > 0 || slnFiles.Count > 0)
        {
            if (isLegacyFramework)
            {
                mode = "legacy";
            }
            else if (mauiProjects.Any(p => !string.IsNullOrWhiteSpace(p.WindowsTfm)))
            {
                mode = "maui";
            }
            else
            {
                mode = "modern";
            }
        }

        return new DotnetDetectionResult(mode, slnFiles, csprojFiles, testProjects, mauiProjects, nonMauiTestProjects);
    }

    public static IReadOnlyList<string> SelectSolutionTargets(
        IReadOnlyList<string> slnFiles,
        string mode = "modern")
    {
        if (slnFiles.Count == 0)
        {
            return [];
        }

        var groups = new Dictionary<string, (string? Sln, string? Slnx)>(StringComparer.OrdinalIgnoreCase);
        var sorted = slnFiles.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var filePath in sorted)
        {
            var ext = Path.GetExtension(filePath);
            var dir = Path.GetDirectoryName(filePath) ?? string.Empty;
            var stem = Path.GetFileNameWithoutExtension(filePath);
            var key = $"{Path.GetFullPath(dir)}\0{stem}";

            groups.TryGetValue(key, out var current);
            if (string.Equals(ext, ".sln", StringComparison.OrdinalIgnoreCase))
            {
                current.Sln ??= filePath;
            }
            else if (string.Equals(ext, ".slnx", StringComparison.OrdinalIgnoreCase))
            {
                current.Slnx ??= filePath;
            }

            groups[key] = current;
        }

        var selected = new List<string>();
        foreach (var g in groups.Values)
        {
            if (g.Sln is not null && g.Slnx is not null)
            {
                selected.Add(string.Equals(mode, "legacy", StringComparison.OrdinalIgnoreCase) ? g.Sln : g.Slnx);
            }
            else if (g.Sln is not null)
            {
                selected.Add(g.Sln);
            }
            else if (g.Slnx is not null)
            {
                selected.Add(g.Slnx);
            }
        }

        selected.Sort(StringComparer.OrdinalIgnoreCase);
        return selected;
    }

    public static IReadOnlyList<NodeProjectInfo> DetectNodeProjects(
        string targetDir,
        IGitIgnoreMatcher? gitIgnoreMatcher = null)
    {
        var resolvedDir = Path.GetFullPath(targetDir);
        var pkgFiles = FindFilesByPredicate(
            resolvedDir,
            (_, name) => string.Equals(name, "package.json", StringComparison.OrdinalIgnoreCase),
            maxDepth: 2,
            gitIgnoreMatcher);

        var projects = new List<NodeProjectInfo>();
        foreach (var pkgPath in pkgFiles)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(pkgPath, Encoding.UTF8));
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("scripts", out var scriptsEl) ||
                    scriptsEl.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var checkScript = TryGetNonEmptyString(scriptsEl, "check");
                var buildScript = TryGetNonEmptyString(scriptsEl, "build");
                var testScript = TryGetNonEmptyString(scriptsEl, "test");

                if (checkScript is null && buildScript is null && testScript is null)
                {
                    continue;
                }

                var dir = Path.GetDirectoryName(pkgPath) ?? resolvedDir;
                var relRaw = Path.GetRelativePath(resolvedDir, dir);
                var relDir = string.IsNullOrEmpty(relRaw) || relRaw == "."
                    ? "."
                    : relRaw.Replace('\\', '/');
                var name = TryGetNonEmptyString(root, "name") ?? relDir;
                var isVitest = testScript is not null && VitestRegex().IsMatch(testScript);

                projects.Add(new NodeProjectInfo(
                    pkgPath,
                    dir,
                    relDir,
                    name,
                    checkScript,
                    buildScript,
                    testScript,
                    isVitest));
            }
            catch
            {
                // Ignore malformed package.json during discovery
            }
        }

        return projects;
    }

    public static bool DetectPythonProject(string targetDir)
    {
        var resolvedDir = Path.GetFullPath(targetDir);
        return File.Exists(Path.Combine(resolvedDir, "pyproject.toml")) ||
               File.Exists(Path.Combine(resolvedDir, "requirements.txt"));
    }

    private static bool HasCustomVerifyCommands(string rootPath)
    {
        var configPath = Path.Combine(rootPath, ".antigravity-sdlc.json");
        if (!File.Exists(configPath))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(configPath, Encoding.UTF8));
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("customVerifyCommands", out var el) &&
                   el.ValueKind == JsonValueKind.Array &&
                   el.GetArrayLength() > 0;
        }
        catch
        {
            return false;
        }
    }

    private static List<string> FindFilesByPredicate(
        string rootDir,
        Func<string, string, bool> predicate,
        int maxDepth,
        IGitIgnoreMatcher? gitIgnoreMatcher)
    {
        var results = new List<string>();

        void Walk(string currentDir, int depth)
        {
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(currentDir)
                    .EnumerateFileSystemInfos()
                    .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                return;
            }

            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo)
                {
                    if (IgnoredDirs.Contains(entry.Name))
                    {
                        continue;
                    }

                    if (gitIgnoreMatcher is not null)
                    {
                        var relDir = Path.GetRelativePath(rootDir, entry.FullName).Replace('\\', '/');
                        if (gitIgnoreMatcher.IsIgnored(rootDir, relDir, isDirectory: true))
                        {
                            continue;
                        }
                    }

                    if (depth < maxDepth)
                    {
                        Walk(entry.FullName, depth + 1);
                    }
                }
                else if (entry is FileInfo)
                {
                    if (predicate(entry.FullName, entry.Name))
                    {
                        if (gitIgnoreMatcher is not null)
                        {
                            var relFile = Path.GetRelativePath(rootDir, entry.FullName).Replace('\\', '/');
                            if (gitIgnoreMatcher.IsIgnored(rootDir, relFile, isDirectory: false))
                            {
                                continue;
                            }
                        }

                        results.Add(entry.FullName);
                    }
                }
            }
        }

        Walk(rootDir, 0);
        return results;
    }

    private static string? TryGetNonEmptyString(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var el) && el.ValueKind == JsonValueKind.String)
        {
            var value = el.GetString();
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    private static bool DefaultIsCommandAvailable(string executableName)
    {
        if (OperatingSystem.IsWindows() &&
            string.Equals(executableName, "npm", StringComparison.OrdinalIgnoreCase))
        {
            return ControlledProcessRunner.TryResolveWindowsNpmCli(out _, out _);
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var dirs = pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string[] candidates = OperatingSystem.IsWindows()
            ? [$"{executableName}.exe", $"{executableName}.cmd", $"{executableName}.bat", executableName]
            : [executableName];

        foreach (var dir in dirs)
        {
            foreach (var candidate in candidates)
            {
                try
                {
                    if (File.Exists(Path.Combine(dir, candidate)))
                    {
                        return true;
                    }
                }
                catch
                {
                    // Ignore inaccessible PATH entry
                }
            }
        }

        return false;
    }
}
