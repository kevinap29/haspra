using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Haspra.Core.Common;
using Microsoft.Extensions.Logging;

namespace Haspra.Execution;

public sealed class CodeSearchEngine(
    IWorkspacePathGuard pathGuard,
    IGitIgnoreMatcher gitIgnoreMatcher,
    ILogger<CodeSearchEngine> logger) : ICodeSearchEngine
{
    private static readonly Lazy<string?> RipgrepPath = new(FindRipgrepBinary);

    public async Task<Result<IReadOnlyList<CodeSearchQueryResult>>> SearchAsync(
        string workspaceRootPath,
        IReadOnlyList<CodeSearchQuery> queries,
        CancellationToken ct = default)
    {
        var results = new CodeSearchQueryResult[queries.Count];
        for (var i = 0; i < queries.Count; i++)
        {
            var query = queries[i];
            var searchRoot = workspaceRootPath;
            if (!string.IsNullOrWhiteSpace(query.Path))
            {
                var guard = pathGuard.ResolveAndValidatePath(workspaceRootPath, query.Path, allowNonExistentTarget: false);
                if (!guard.IsAllowed) return Result<IReadOnlyList<CodeSearchQueryResult>>.Failure(guard.Error!);
                searchRoot = guard.ResolvedFullPath!;
            }

            if (query.Type == "glob")
            {
                var globMatches = ExecuteGlobSearch(workspaceRootPath, searchRoot, query);
                results[i] = new CodeSearchQueryResult(i, globMatches, globMatches.Count);
                continue;
            }

            if (RipgrepPath.Value is not null && Directory.Exists(searchRoot))
            {
                var rgMatches = await TryRipgrepSearchAsync(RipgrepPath.Value, workspaceRootPath, searchRoot, query, ct).ConfigureAwait(false);
                if (rgMatches is not null)
                {
                    results[i] = new CodeSearchQueryResult(i, rgMatches, rgMatches.Count);
                    continue;
                }
            }

            var fallbackMatches = ExecuteManagedFallbackSearch(workspaceRootPath, searchRoot, query, ct);
            results[i] = new CodeSearchQueryResult(i, fallbackMatches, fallbackMatches.Count);
        }

        return Result<IReadOnlyList<CodeSearchQueryResult>>.Success(results);
    }

    private List<string> ExecuteGlobSearch(string workspaceRoot, string searchRoot, CodeSearchQuery query)
    {
        var regex = GlobToRegex(query.Pattern, query.CaseSensitive);
        var matches = new List<string>();
        foreach (var file in EnumerateSafeFiles(workspaceRoot, searchRoot))
        {
            var rel = Path.GetRelativePath(workspaceRoot, file).Replace('\\', '/');
            if (regex.IsMatch(rel) || regex.IsMatch(Path.GetFileName(file)))
            {
                matches.Add(rel);
                if (matches.Count >= query.MaxResults) break;
            }
        }
        return matches;
    }

    private async Task<List<string>?> TryRipgrepSearchAsync(string rgExe, string workspaceRoot, string searchRoot, CodeSearchQuery query, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = rgExe, WorkingDirectory = workspaceRoot, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };

            psi.ArgumentList.Add("--no-follow");
            psi.ArgumentList.Add("--line-number");
            psi.ArgumentList.Add("--no-heading");
            psi.ArgumentList.Add("--color=never");
            foreach (var g in new[] { "!.git/**", "!.env*", "!*.key", "!*.pem", "!secrets.dat" })
            {
                psi.ArgumentList.Add("-g");
                psi.ArgumentList.Add(g);
            }

            if (query.Type == "text") psi.ArgumentList.Add("--fixed-strings");
            if (!query.CaseSensitive) psi.ArgumentList.Add("--ignore-case");
            if (query.ContextLines > 0 && query.OutputMode == "content") { psi.ArgumentList.Add("-C"); psi.ArgumentList.Add(query.ContextLines.ToString()); }
            if (query.OutputMode == "files_with_matches") psi.ArgumentList.Add("--files-with-matches");
            else if (query.OutputMode == "count") psi.ArgumentList.Add("--count");

            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add(query.Pattern);
            psi.ArgumentList.Add(searchRoot);

            using var proc = Process.Start(psi);
            if (proc is null) return null;

            var output = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            if (proc.ExitCode > 1) return null;

            return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.TrimEnd('\r'))
                .Where(l => !IsSecretLineMatch(workspaceRoot, l))
                .Take(query.MaxResults)
                .ToList();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Ripgrep search failed, falling back to managed scanner.");
            return null;
        }
    }

    private bool IsSecretLineMatch(string workspaceRoot, string rgLine)
    {
        var colonIdx = rgLine.IndexOf(':');
        var candidatePath = colonIdx > 0 ? rgLine[..colonIdx] : rgLine;
        var rel = candidatePath.StartsWith(workspaceRoot, StringComparison.OrdinalIgnoreCase)
            ? Path.GetRelativePath(workspaceRoot, candidatePath).Replace('\\', '/')
            : candidatePath.Replace('\\', '/');
        return pathGuard.IsSecretPath(rel);
    }

    private List<string> ExecuteManagedFallbackSearch(string workspaceRoot, string searchRoot, CodeSearchQuery query, CancellationToken ct)
    {
        Regex? regex = query.Type == "regex"
            ? new Regex(query.Pattern, query.CaseSensitive ? RegexOptions.Compiled : RegexOptions.Compiled | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2))
            : null;

        var comparison = query.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var files = EnumerateSafeFiles(workspaceRoot, searchRoot).ToList();
        var bag = new ConcurrentBag<string>();

        Parallel.ForEach(files, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, (file, loopState) =>
        {
            if (bag.Count >= query.MaxResults) { loopState.Stop(); return; }
            if (IsBinaryFile(file)) return;

            string[] lines;
            try { lines = File.ReadAllLines(file); } catch { return; }

            var rel = Path.GetRelativePath(workspaceRoot, file).Replace('\\', '/');
            var fileMatchCount = 0;
            for (var lineIdx = 0; lineIdx < lines.Length; lineIdx++)
            {
                var line = lines[lineIdx];
                if (!(regex is not null ? regex.IsMatch(line) : line.Contains(query.Pattern, comparison))) continue;
                fileMatchCount++;
                if (query.OutputMode == "files_with_matches") { bag.Add(rel); return; }
                if (query.OutputMode == "content")
                {
                    bag.Add($"{rel}:{lineIdx + 1}:{line}");
                    if (bag.Count >= query.MaxResults) { loopState.Stop(); return; }
                }
            }
            if (query.OutputMode == "count" && fileMatchCount > 0) bag.Add($"{rel}:{fileMatchCount}");
        });

        return bag.OrderBy(s => s, StringComparer.Ordinal).Take(query.MaxResults).ToList();
    }

    private IEnumerable<string> EnumerateSafeFiles(string workspaceRoot, string searchRoot)
    {
        if (File.Exists(searchRoot))
        {
            var rel = Path.GetRelativePath(workspaceRoot, searchRoot).Replace('\\', '/');
            if (!pathGuard.IsSecretPath(rel) && !gitIgnoreMatcher.IsIgnored(workspaceRoot, rel, isDirectory: false)) yield return searchRoot;
            yield break;
        }
        if (!Directory.Exists(searchRoot)) yield break;

        var stack = new Stack<string>();
        stack.Push(searchRoot);
        while (stack.Count > 0)
        {
            var currentDir = stack.Pop();
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(currentDir); } catch { continue; }

            foreach (var entry in entries)
            {
                FileAttributes attrs;
                try { attrs = File.GetAttributes(entry); } catch { continue; }
                if ((attrs & FileAttributes.ReparsePoint) != 0) continue;

                var isDir = (attrs & FileAttributes.Directory) != 0;
                var rel = Path.GetRelativePath(workspaceRoot, entry).Replace('\\', '/');
                if (pathGuard.IsSecretPath(rel) || gitIgnoreMatcher.IsIgnored(workspaceRoot, rel, isDir)) continue;

                if (isDir) stack.Push(entry);
                else yield return entry;
            }
        }
    }

    private static bool IsBinaryFile(string filePath)
    {
        try
        {
            var buffer = new byte[8192];
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var read = fs.Read(buffer, 0, buffer.Length);
            for (var i = 0; i < read; i++) { if (buffer[i] == 0x00) return true; }
            return false;
        }
        catch { return true; }
    }

    private static Regex GlobToRegex(string glob, bool caseSensitive)
    {
        var pattern = "^" + Regex.Escape(glob.Replace('\\', '/')).Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]") + "$";
        return new Regex(pattern, caseSensitive ? RegexOptions.Compiled : RegexOptions.Compiled | RegexOptions.IgnoreCase);
    }

    private static string? FindRipgrepBinary()
    {
        var candidate = OperatingSystem.IsWindows() ? "rg.exe" : "rg";
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return null;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var full = Path.Combine(dir.Trim(), candidate);
            if (File.Exists(full)) return full;
        }
        return null;
    }
}
