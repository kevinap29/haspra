using System.Diagnostics;
using Haspra.Core.Common;

namespace Haspra.Execution;

public sealed class GitContextService : IGitContextService
{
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
        }

        var (exitCode, stdout, stderr) = await RunGitAsync(workspaceRootPath, args, ct).ConfigureAwait(false);
        if (exitCode != 0)
        {
            var msg = string.IsNullOrWhiteSpace(stderr) ? $"git exited with code {exitCode}" : stderr.Trim();
            if (msg.Contains("not a git repository", StringComparison.OrdinalIgnoreCase))
                return Result<GitReadOnlyResult>.Failure(HaspraErrorCodes.NotAGitRepository, 5, "Target workspace is not a Git repository.");
            return Result<GitReadOnlyResult>.Failure(HaspraErrorCodes.InternalError, 5, msg);
        }

        return Result<GitReadOnlyResult>.Success(new GitReadOnlyResult(branchInfo.CurrentBranch, branchInfo.IsOnProtectedBranch, stdout));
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
            FileName = "git", WorkingDirectory = workingDirectory, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, CreateNoWindow = true
        };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi);
        if (proc is null) return (-1, string.Empty, "Failed to start git process.");

        proc.StandardInput.Close();
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        return (proc.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
    }
}
