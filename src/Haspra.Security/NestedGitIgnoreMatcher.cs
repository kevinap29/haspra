using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Haspra.Core.Common;

namespace Haspra.Security;

public sealed class NestedGitIgnoreMatcher : IGitIgnoreMatcher
{
    private const int MaxDepth = 8;
    internal const int MaxGitIgnoreFileBytes = 256 * 1024;
    internal const int MaxRulesPerWorkspace = 4_000;
    private static readonly TimeSpan RuleMatchTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private readonly ConcurrentDictionary<string, CompiledIgnoreSet> _cache = new(StringComparer.OrdinalIgnoreCase);

    public bool IsIgnored(string workspaceRootPath, string relativePath, bool isDirectory)
    {
        if (string.IsNullOrWhiteSpace(workspaceRootPath) || string.IsNullOrWhiteSpace(relativePath)) return false;
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        if (normalized.Length == 0 || normalized == ".") return false;

        var compiled = _cache.GetOrAdd(Path.GetFullPath(workspaceRootPath), CompileWorkspace);
        var ignored = false;
        foreach (var rule in compiled.Rules)
        {
            if (rule.Matches(normalized, isDirectory)) ignored = !rule.IsNegated;
        }
        return ignored;
    }

    public GitIgnoreStats GetStats(string workspaceRootPath)
    {
        var compiled = _cache.GetOrAdd(Path.GetFullPath(workspaceRootPath), CompileWorkspace);
        return new GitIgnoreStats(compiled.FileCount, compiled.Rules.Count);
    }

    public void InvalidateCache(string? workspaceRootPath = null)
    {
        if (string.IsNullOrWhiteSpace(workspaceRootPath)) _cache.Clear();
        else _cache.TryRemove(Path.GetFullPath(workspaceRootPath), out _);
    }

    private static CompiledIgnoreSet CompileWorkspace(string rootPath)
    {
        if (!Directory.Exists(rootPath)) return new CompiledIgnoreSet(0, []);

        var ignoreFiles = new List<(string ScopePrefix, string FilePath)>();
        var queue = new Queue<(string Dir, string ScopePrefix, int Depth)>();
        queue.Enqueue((rootPath, string.Empty, 0));

        while (queue.Count > 0)
        {
            var (dir, scope, depth) = queue.Dequeue();
            var gitignorePath = Path.Combine(dir, ".gitignore");
            if (File.Exists(gitignorePath)) ignoreFiles.Add((scope, gitignorePath));
            if (depth >= MaxDepth) continue;

            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(dir); } catch { continue; }

            foreach (var sub in subDirs.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(sub);
                if (name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("obj", StringComparison.OrdinalIgnoreCase)) continue;

                try { if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }

                var nextScope = string.IsNullOrEmpty(scope) ? name : $"{scope}/{name}";
                queue.Enqueue((sub, nextScope, depth + 1));
            }
        }

        var rules = new List<CompiledRule>();
        var loadedFileCount = 0;
        foreach (var (scope, filePath) in ignoreFiles)
        {
            if (rules.Count >= MaxRulesPerWorkspace)
            {
                break;
            }

            var lines = TryReadBoundedLines(filePath, MaxGitIgnoreFileBytes);
            if (lines is null)
            {
                continue;
            }

            loadedFileCount++;
            foreach (var rawLine in lines)
            {
                if (rules.Count >= MaxRulesPerWorkspace)
                {
                    break;
                }

                var rule = TryCompileRule(scope, rawLine);
                if (rule is not null)
                {
                    rules.Add(rule);
                }
            }
        }

        return new CompiledIgnoreSet(loadedFileCount, rules);
    }

    private static List<string>? TryReadBoundedLines(string filePath, int maxBytes)
    {
        try
        {
            using var fs = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: 8192,
                useAsync: false);

            if (fs.CanSeek && fs.Length > maxBytes)
            {
                return null;
            }

            var initialCapacity = fs.CanSeek ? (int)Math.Min(fs.Length, maxBytes) : 8192;
            using var ms = new MemoryStream(initialCapacity);
            var buffer = new byte[8192];
            long totalRead = 0;

            while (true)
            {
                var read = fs.Read(buffer, 0, buffer.Length);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
                if (totalRead > maxBytes)
                {
                    return null;
                }

                ms.Write(buffer, 0, read);
            }

            ms.Position = 0;
            using var reader = new StreamReader(ms, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                lines.Add(line);
            }

            return lines;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static CompiledRule? TryCompileRule(string scopePrefix, string rawLine)
    {
        var line = rawLine.TrimEnd('\r', '\n');
        if (string.IsNullOrWhiteSpace(line)) return null;
        var trimmed = line.Trim();
        if (trimmed.StartsWith('#')) return null;

        var negated = trimmed.StartsWith('!');
        if (negated) trimmed = trimmed[1..];
        if (string.IsNullOrEmpty(trimmed)) return null;

        var directoryOnly = trimmed.EndsWith('/');
        if (directoryOnly) trimmed = trimmed.TrimEnd('/');

        var anchored = trimmed.StartsWith('/');
        if (anchored) trimmed = trimmed.TrimStart('/');
        if (string.IsNullOrEmpty(trimmed)) return null;

        var hasSlash = trimmed.Contains('/');
        var regexPattern = BuildRegex(trimmed, anchored || hasSlash);
        var options = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? RegexOptions.CultureInvariant | RegexOptions.IgnoreCase
            : RegexOptions.CultureInvariant;

        return new CompiledRule(scopePrefix, negated, directoryOnly, new Regex(regexPattern, options, RuleMatchTimeout));
    }

    private static string BuildRegex(string pattern, bool anchoredToScope)
    {
        while (pattern.Contains("***", StringComparison.Ordinal))
        {
            pattern = pattern.Replace("***", "**", StringComparison.Ordinal);
        }

        var sb = new StringBuilder();
        sb.Append('^');
        if (!anchoredToScope) sb.Append("(?:.*/)?");

        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '*')
            {
                if (i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    if (i + 2 < pattern.Length && pattern[i + 2] == '/') { sb.Append("(?:.*/)?"); i += 2; }
                    else { sb.Append(".*"); i += 1; }
                }
                else sb.Append("[^/]*");
            }
            else if (c == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(c.ToString()));
        }

        sb.Append("(?:/.*)?$");
        return sb.ToString();
    }

    private sealed record CompiledIgnoreSet(int FileCount, List<CompiledRule> Rules);

    private sealed record CompiledRule(string ScopePrefix, bool IsNegated, bool DirectoryOnly, Regex Matcher)
    {
        public bool Matches(string normalizedPath, bool isDirectory)
        {
            string scopedPath;
            if (string.IsNullOrEmpty(ScopePrefix)) scopedPath = normalizedPath;
            else
            {
                var prefixWithSlash = ScopePrefix + "/";
                if (!normalizedPath.StartsWith(prefixWithSlash, PathComparison)) return false;
                scopedPath = normalizedPath[prefixWithSlash.Length..];
            }

            try
            {
                if (DirectoryOnly)
                {
                    if (isDirectory && Matcher.IsMatch(scopedPath)) return true;
                    var slashIdx = scopedPath.IndexOf('/');
                    while (slashIdx > 0)
                    {
                        if (Matcher.IsMatch(scopedPath[..slashIdx])) return true;
                        slashIdx = scopedPath.IndexOf('/', slashIdx + 1);
                    }
                    return false;
                }

                return Matcher.IsMatch(scopedPath);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
    }
}
