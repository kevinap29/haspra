using System.Diagnostics;
using Haspra.Core.Common;

namespace Haspra.Execution;

public sealed class GitContextService(IWorkspacePathGuard pathGuard) : IGitContextService
{
    private static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(15);

    public async Task<GitBranchInfo> GetBranchInfoAsync(
        string workspaceRootPath, IReadOnlyList<string> protectedBranches, CancellationToken ct = default)
    {
        if (!IsGitDirectoryPresent(workspaceRootPath)) return new GitBranchInfo(false, null, false);

        var (exitCode, stdout, _) = await RunGitAsync(workspaceRootPath, ["rev-parse", "--abbrev-ref", "HEAD"], ct).ConfigureAwait(false);
        if (exitCode != 0) return new GitBranchInfo(false, null, false);

        var branch = stdout.Trim();
        if (string.IsNullOrWhiteSpace(branch)) return new GitBranchInfo(true, null, false);

        var isProtected = protectedBranches.Any(pb => string.Equals(pb, branch, StringComparison.OrdinalIgnoreCase));
        return new GitBranchInfo(true, branch, isProtected);
    }

    public async Task<Result<GitReadOnlyResult>> ExecuteReadOnlyAsync(
        string workspaceRootPath, string mode, string? relativePath, IReadOnlyList<string> protectedBranches, CancellationToken ct = default)
    {
        if (!IsGitDirectoryPresent(workspaceRootPath))
            return Result<GitReadOnlyResult>.Failure(HaspraErrorCodes.NotAGitRepository, 5, "Target workspace is not a Git repository.");

        var branchInfo = await GetBranchInfoAsync(workspaceRootPath, protectedBranches, ct).ConfigureAwait(false);
        var args = mode switch
        {
            "status" => new List<string> { "status", "-s" },
            "diff_unstaged" => new List<string> { "diff" },
            "diff_staged" => new List<string> { "diff", "--cached" },
            "diff_stat" => new List<string> { "diff", "--stat" },
            _ => new List<string> { "status", "-s" }
        };

        if (!string.IsNullOrWhiteSpace(relativePath) && relativePath != ".")
        {
            args.Add("--");
            args.Add(relativePath);
            var isDiffMode = mode is "diff_unstaged" or "diff_staged" or "diff_stat";
            if (isDiffMode)
            {
                var candidateFull = Path.Combine(workspaceRootPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
                if (Directory.Exists(candidateFull))
                {
                    AppendSecretExcludePathspecs(args);
                }
            }
        }
        else if (mode is "diff_unstaged" or "diff_staged" or "diff_stat")
        {
            args.Add("--");
            args.Add(".");
            AppendSecretExcludePathspecs(args);
        }

        var (exitCode, stdout, stderr) = await RunGitAsync(workspaceRootPath, args, ct).ConfigureAwait(false);
        if (exitCode != 0)
        {
            var msg = string.IsNullOrWhiteSpace(stderr) ? $"git exited with code {exitCode}" : stderr.Trim();
            if (msg.Contains("not a git repository", StringComparison.OrdinalIgnoreCase))
                return Result<GitReadOnlyResult>.Failure(HaspraErrorCodes.NotAGitRepository, 5, "Target workspace is not a Git repository.");
            return Result<GitReadOnlyResult>.Failure(HaspraErrorCodes.InternalError, 5, msg);
        }

        if (mode == "status")
        {
            stdout = FilterSecretStatusLines(stdout);
        }

        return Result<GitReadOnlyResult>.Success(new GitReadOnlyResult(branchInfo.CurrentBranch, branchInfo.IsOnProtectedBranch, stdout));
    }

    private void AppendSecretExcludePathspecs(List<string> args)
    {
        foreach (var pattern in pathGuard.HardSecretDenylistPatterns)
        {
            if (string.Equals(pattern, ".git", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            args.Add($":(exclude,icase){pattern}");
            args.Add($":(exclude,icase)**/{pattern}");
        }
    }

    private string FilterSecretStatusLines(string rawStatusOutput)
    {
        if (string.IsNullOrEmpty(rawStatusOutput))
        {
            return rawStatusOutput;
        }

        var lines = rawStatusOutput.Replace("\r\n", "\n").Split('\n');
        var kept = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            if (string.IsNullOrEmpty(line))
            {
                continue;
            }

            // git status -s format: 'XY path' or 'XY old -> new'
            var pathPart = line.Length > 3 ? line[3..].Trim() : line.Trim();
            var targets = pathPart.Contains(" -> ", StringComparison.Ordinal)
                ? pathPart.Split(" -> ", StringSplitOptions.RemoveEmptyEntries)
                : [pathPart];

            var isSecret = false;
            foreach (var rawTarget in targets)
            {
                var cleanTarget = rawTarget.Trim().Trim('"');
                if (pathGuard.IsSecretPath(cleanTarget))
                {
                    isSecret = true;
                    break;
                }
            }

            if (!isSecret)
            {
                kept.Add(line);
            }
        }

        return kept.Count == 0 ? string.Empty : string.Join('\n', kept) + "\n";
    }

    private static bool IsGitDirectoryPresent(string workspaceRootPath)
    {
        if (!Directory.Exists(workspaceRootPath)) return false;
        var dotGit = Path.Combine(workspaceRootPath, ".git");
        return Directory.Exists(dotGit) || File.Exists(dotGit);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunGitAsync(
        string workingDirectory, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true
        };

        ProcessEnvironmentSanitizer.Sanitize(psi);
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi);
        if (proc is null) return (-1, string.Empty, "Failed to start git process.");

        proc.StandardInput.Close();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(GitTimeout);

        try
        {
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return (proc.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            return (-1, string.Empty, "git read-only command timed out or was cancelled.");
        }
    }
}
