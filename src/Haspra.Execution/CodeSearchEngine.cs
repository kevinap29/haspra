using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Haspra.Core.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Haspra.Execution;

public sealed partial class CodeSearchEngine(
    IWorkspacePathGuard pathGuard,
    IGitIgnoreMatcher gitIgnoreMatcher,
    ILogger<CodeSearchEngine> logger,
    IOptions<HaspraOptions>? options = null) : ICodeSearchEngine
{
    private static readonly Lazy<string?> RipgrepPath = new(FindRipgrepBinary);
    private static readonly TimeSpan RipgrepTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan GlobMatchTimeout = TimeSpan.FromMilliseconds(100);
    private const long DefaultMaxRipgrepCaptureBytes = 2L * 1024 * 1024;
    private const int MaxRipgrepLineChars = 32_768;

    [EditorBrowsable(EditorBrowsableState.Never)]
    internal TimeSpan FallbackRegexTimeout { get; set; } = TimeSpan.FromSeconds(2);

    private long MaxRipgrepCaptureBytes =>
        Math.Max(1024L, options?.Value.RunChecks.MaxCapturedOutputBytes ?? DefaultMaxRipgrepCaptureBytes);

    [GeneratedRegex(@"^(?<path>.+?)(?::\d+:|-\d+-)", RegexOptions.Compiled)]
    private static partial Regex RgContentLineRegex();

    [GeneratedRegex(@"^(?<path>.+?):\d+$", RegexOptions.Compiled)]
    private static partial Regex RgCountLineRegex();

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
            bool isMatch;
            try
            {
                isMatch = regex.IsMatch(rel) || regex.IsMatch(Path.GetFileName(file));
            }
            catch (RegexMatchTimeoutException)
            {
                break;
            }

            if (isMatch)
            {
                matches.Add(rel);
                if (matches.Count >= query.MaxResults) break;
            }
        }
        return matches;
    }

    private async Task<List<string>?> TryRipgrepSearchAsync(
        string rgExe,
        string workspaceRoot,
        string searchRoot,
        CodeSearchQuery query,
        CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = rgExe,
                WorkingDirectory = workspaceRoot,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            ProcessEnvironmentSanitizer.Sanitize(psi);

            psi.ArgumentList.Add("--no-follow");
            psi.ArgumentList.Add("--line-number");
            psi.ArgumentList.Add("--no-heading");
            psi.ArgumentList.Add("--color=never");

            // Case-insensitive exclusion of the ENTIRE Gate 2 Hard Secret Denylist
            foreach (var pattern in pathGuard.HardSecretDenylistPatterns)
            {
                psi.ArgumentList.Add("--iglob");
                psi.ArgumentList.Add($"!{pattern}");
                psi.ArgumentList.Add("--iglob");
                psi.ArgumentList.Add($"!**/{pattern}");
                if (pattern.Equals(".git", StringComparison.OrdinalIgnoreCase))
                {
                    psi.ArgumentList.Add("--iglob");
                    psi.ArgumentList.Add("!.git/**");
                    psi.ArgumentList.Add("--iglob");
                    psi.ArgumentList.Add("!**/.git/**");
                }
            }

            if (query.Type == "text") psi.ArgumentList.Add("--fixed-strings");
            if (!query.CaseSensitive) psi.ArgumentList.Add("--ignore-case");
            if (query.ContextLines > 0 && query.OutputMode == "content")
            {
                psi.ArgumentList.Add("-C");
                psi.ArgumentList.Add(query.ContextLines.ToString());
            }

            if (query.OutputMode == "files_with_matches") psi.ArgumentList.Add("--files-with-matches");
            else if (query.OutputMode == "count") psi.ArgumentList.Add("--count");

            // Pass relative target path (e.g. ".") so rg outputs workspace-relative paths without Windows drive colons
            var relSearchTarget = Path.GetRelativePath(workspaceRoot, searchRoot).Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(relSearchTarget)) relSearchTarget = ".";

            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add(query.Pattern);
            psi.ArgumentList.Add(relSearchTarget);

            using var proc = Process.Start(psi);
            if (proc is null) return null;
            proc.StandardInput.Close();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(RipgrepTimeout);

            List<string> filtered;
            bool stoppedEarly;
            try
            {
                var stderrTask = DrainAndDiscardAsync(proc.StandardError, timeoutCts.Token);
                (filtered, stoppedEarly) = await ReadRipgrepFilteredLinesAsync(
                    proc.StandardOutput,
                    workspaceRoot,
                    query,
                    MaxRipgrepCaptureBytes,
                    timeoutCts.Token).ConfigureAwait(false);

                if (stoppedEarly)
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                    try { await proc.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { }
                    try { await stderrTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { }
                }
                else
                {
                    await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                    await stderrTask.ConfigureAwait(false);
                    if (proc.ExitCode > 1) return null;
                }
            }
            catch (OperationCanceledException)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                try { await proc.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { }
                return null;
            }

            return filtered;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Ripgrep search failed, falling back to managed scanner.");
            return null;
        }
    }

    internal async Task<(List<string> Matches, bool StoppedEarly)> ReadRipgrepFilteredLinesAsync(
        TextReader reader,
        string workspaceRoot,
        CodeSearchQuery query,
        long maxCaptureBytes,
        CancellationToken ct)
    {
        var filtered = new List<string>();
        var stoppedEarly = false;
        var buffer = new char[4096];
        var lineBuilder = new StringBuilder();
        long totalBytesRead = 0;

        bool ProcessLine(string line)
        {
            if (line.Length == 0)
            {
                return false;
            }

            if (line == "--")
            {
                if (filtered.Count > 0 && filtered[^1] != "--")
                {
                    filtered.Add(line);
                }

                return false;
            }

            if (IsSecretLineMatch(workspaceRoot, line, query.OutputMode))
            {
                return false;
            }

            filtered.Add(NormalizeRgRelativeLine(line, query.OutputMode));
            return filtered.Count >= query.MaxResults;
        }

        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0) break;

            totalBytesRead += Encoding.UTF8.GetByteCount(buffer, 0, read);

            for (var i = 0; i < read; i++)
            {
                var ch = buffer[i];
                if (ch == '\r') continue;

                if (ch == '\n')
                {
                    var line = lineBuilder.ToString();
                    lineBuilder.Clear();
                    if (ProcessLine(line))
                    {
                        stoppedEarly = true;
                        break;
                    }
                }
                else if (lineBuilder.Length < MaxRipgrepLineChars)
                {
                    lineBuilder.Append(ch);
                }
            }

            if (stoppedEarly)
            {
                break;
            }

            if (totalBytesRead >= maxCaptureBytes)
            {
                stoppedEarly = true;
                break;
            }
        }

        if (!stoppedEarly && lineBuilder.Length > 0)
        {
            ProcessLine(lineBuilder.ToString());
        }

        if (filtered.Count > 0 && filtered[^1] == "--")
        {
            filtered.RemoveAt(filtered.Count - 1);
        }

        return (filtered, stoppedEarly);
    }

    private static async Task DrainAndDiscardAsync(TextReader reader, CancellationToken ct)
    {
        var buffer = new char[2048];
        try
        {
            while (await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false) > 0)
            {
            }
        }
        catch
        {
        }
    }

    internal bool IsSecretLineMatch(string workspaceRoot, string rgLine, string outputMode)
    {
        if (string.IsNullOrWhiteSpace(rgLine) || rgLine == "--")
        {
            return false;
        }

        string candidatePath;
        if (outputMode == "files_with_matches")
        {
            candidatePath = rgLine.Trim();
        }
        else if (outputMode == "count")
        {
            var m = RgCountLineRegex().Match(rgLine);
            candidatePath = m.Success ? m.Groups["path"].Value : rgLine;
        }
        else
        {
            var m = RgContentLineRegex().Match(rgLine);
            candidatePath = m.Success ? m.Groups["path"].Value : rgLine;
        }

        var normalized = NormalizeCandidatePath(workspaceRoot, candidatePath);
        return pathGuard.IsSecretPath(normalized);
    }

    private static string NormalizeCandidatePath(string workspaceRoot, string candidatePath)
    {
        var trimmed = candidatePath.Trim();
        if (trimmed.StartsWith(workspaceRoot, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = Path.GetRelativePath(workspaceRoot, trimmed);
        }

        trimmed = trimmed.Replace('\\', '/');
        while (trimmed.StartsWith("./", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..];
        }
        return trimmed;
    }

    internal static string NormalizeRgRelativeLine(string line, string outputMode = "content")
    {
        if (string.IsNullOrEmpty(line) || line == "--")
        {
            return line;
        }

        if (outputMode == "files_with_matches")
        {
            return NormalizeRelativePathSegment(line);
        }

        if (outputMode == "count")
        {
            var countMatch = RgCountLineRegex().Match(line);
            if (countMatch.Success)
            {
                var pathPart = countMatch.Groups["path"].Value;
                var rest = line[pathPart.Length..];
                return NormalizeRelativePathSegment(pathPart) + rest;
            }
            return NormalizeRelativePathSegment(line);
        }

        var contentMatch = RgContentLineRegex().Match(line);
        if (contentMatch.Success)
        {
            var pathPart = contentMatch.Groups["path"].Value;
            var rest = line[pathPart.Length..];
            return NormalizeRelativePathSegment(pathPart) + rest;
        }

        if (line.StartsWith("./", StringComparison.Ordinal) || line.StartsWith(@".\", StringComparison.Ordinal))
        {
            return line[2..];
        }

        return line;
    }

    private static string NormalizeRelativePathSegment(string rawPath)
    {
        var p = rawPath;
        while (p.StartsWith("./", StringComparison.Ordinal) || p.StartsWith(@".\", StringComparison.Ordinal))
        {
            p = p[2..];
        }
        return p.Replace('\\', '/');
    }

    internal List<string> ExecuteManagedFallbackSearch(
        string workspaceRoot,
        string searchRoot,
        CodeSearchQuery query,
        CancellationToken ct)
    {
        Regex? regex = query.Type == "regex"
            ? new Regex(
                query.Pattern,
                query.CaseSensitive
                    ? RegexOptions.CultureInvariant
                    : RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
                FallbackRegexTimeout)
            : null;

        var comparison = query.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var files = EnumerateSafeFiles(workspaceRoot, searchRoot).ToList();
        var bag = new ConcurrentBag<(string RelPath, int LineNo, string Line)>();
        var contextLines = Math.Clamp(query.ContextLines, 0, 10);
        var maxCaptureBytes = MaxRipgrepCaptureBytes;

        Parallel.ForEach(
            files,
            new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) },
            (file, loopState) =>
            {
                if (loopState.IsStopped || bag.Count >= query.MaxResults) { loopState.Stop(); return; }
                if (IsBinaryFile(file)) return;

                var lines = ReadBoundedFileLines(file, maxCaptureBytes, ct);
                if (lines is null || loopState.IsStopped) return;

                var rel = Path.GetRelativePath(workspaceRoot, file).Replace('\\', '/');
                var matchIndices = new List<int>();

                for (var lineIdx = 0; lineIdx < lines.Count; lineIdx++)
                {
                    if (loopState.IsStopped) return;

                    var line = lines[lineIdx];
                    bool isMatch;
                    try
                    {
                        isMatch = regex is not null ? regex.IsMatch(line) : line.Contains(query.Pattern, comparison);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        loopState.Stop();
                        return;
                    }

                    if (isMatch)
                    {
                        matchIndices.Add(lineIdx);
                        if (query.OutputMode == "files_with_matches")
                        {
                            bag.Add((rel, 0, rel));
                            return;
                        }
                    }
                }

                if (loopState.IsStopped || matchIndices.Count == 0) return;

                if (query.OutputMode == "count")
                {
                    bag.Add((rel, 0, $"{rel}:{matchIndices.Count}"));
                    return;
                }

                if (contextLines == 0)
                {
                    foreach (var idx in matchIndices)
                    {
                        bag.Add((rel, idx + 1, $"{rel}:{idx + 1}:{lines[idx]}"));
                        if (bag.Count >= query.MaxResults) { loopState.Stop(); return; }
                    }
                }
                else
                {
                    var matchSet = new HashSet<int>(matchIndices);
                    var emitted = new SortedSet<int>();
                    foreach (var idx in matchIndices)
                    {
                        var start = Math.Max(0, idx - contextLines);
                        var end = Math.Min(lines.Count - 1, idx + contextLines);
                        for (var k = start; k <= end; k++)
                        {
                            emitted.Add(k);
                        }
                    }

                    foreach (var k in emitted)
                    {
                        var sep = matchSet.Contains(k) ? ':' : '-';
                        bag.Add((rel, k + 1, $"{rel}{sep}{k + 1}{sep}{lines[k]}"));
                        if (bag.Count >= query.MaxResults) { loopState.Stop(); return; }
                    }
                }
            });

        return bag
            .OrderBy(item => item.RelPath, StringComparer.Ordinal)
            .ThenBy(item => item.LineNo)
            .Take(query.MaxResults)
            .Select(item => item.Line)
            .ToList();
    }

    private static List<string>? ReadBoundedFileLines(string filePath, long maxCaptureBytes, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

            var lines = new List<string>();
            var buffer = new char[4096];
            var lineBuilder = new StringBuilder();
            long totalBytesRead = 0;

            while (totalBytesRead < maxCaptureBytes)
            {
                ct.ThrowIfCancellationRequested();
                var maxCharsToRead = (int)Math.Min(buffer.Length, maxCaptureBytes - totalBytesRead);
                var read = reader.Read(buffer, 0, maxCharsToRead);
                if (read == 0) break;

                totalBytesRead += Encoding.UTF8.GetByteCount(buffer, 0, read);

                for (var i = 0; i < read; i++)
                {
                    var ch = buffer[i];
                    if (ch == '\r') continue;

                    if (ch == '\n')
                    {
                        lines.Add(lineBuilder.ToString());
                        lineBuilder.Clear();
                    }
                    else if (lineBuilder.Length < MaxRipgrepLineChars)
                    {
                        lineBuilder.Append(ch);
                    }
                }
            }

            if (lineBuilder.Length > 0)
            {
                lines.Add(lineBuilder.ToString());
            }

            return lines;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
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
        var normalized = glob.Replace('\\', '/');
        while (normalized.Contains("***", StringComparison.Ordinal))
        {
            normalized = normalized.Replace("***", "**", StringComparison.Ordinal);
        }

        var pattern = "^" + Regex.Escape(normalized).Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]") + "$";
        var regexOptions = caseSensitive
            ? RegexOptions.CultureInvariant
            : RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
        return new Regex(pattern, regexOptions, GlobMatchTimeout);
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
