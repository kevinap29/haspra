using System.Text.RegularExpressions;
using Haspra.Core.Common;

namespace Haspra.Execution;

public sealed record AntiSlopFinding(
    string Severity,
    string Rule,
    string FilePath,
    int? LineNumber,
    string Snippet);

public sealed record AntiSlopScanReport(
    bool IsGitRepository,
    int FilesScanned,
    int AddedLinesScanned,
    IReadOnlyList<AntiSlopFinding> Findings)
{
    public int ErrorCount => Findings.Count(f => string.Equals(f.Severity, "ERROR", StringComparison.Ordinal));
    public int WarningCount => Findings.Count(f => string.Equals(f.Severity, "WARNING", StringComparison.Ordinal));
}

/// <summary>
/// Zero-dependency diff-only anti-slop and hygiene scanner.
/// Inspects strictly added lines (<c>+</c>) in unified git diffs so legacy code
/// is never penalized while catching stray debug artifacts, empty catch blocks,
/// local <c>file:///</c> URIs, and hardcoded user-home paths before merge.
/// </summary>
public static partial class DiffAntiSlopScanner
{
    private const int MaxFindings = 100;
    private const int MaxSnippetChars = 120;
    private const int MaxRegexLineChars = 4096;

    private static readonly HashSet<string> JsTsExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".js", ".mjs", ".cjs", ".ts", ".mts", ".cts", ".jsx", ".tsx", ".svelte", ".vue"
    };

    private static readonly HashSet<string> TsExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ts", ".mts", ".cts", ".tsx", ".svelte", ".vue"
    };

    private static readonly HashSet<string> CSharpExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".razor"
    };

    private static readonly HashSet<string> MarkupAndDocExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".mdx", ".html", ".htm", ".svelte", ".razor", ".jsx", ".tsx", ".vue"
    };

    private static readonly HashSet<string> SkippedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "package-lock.json", "pnpm-lock.yaml", "yarn.lock", "bun.lock", "bun.lockb"
    };

    [GeneratedRegex(@"^@@ -\d+(?:,\d+)? \+(\d+)(?:,\d+)? @@", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex HunkHeaderRegex();

    [GeneratedRegex(@"\bconsole\.(?:log|debug|trace)\s*\(|\bdebugger\s*;?", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex JsDebugRegex();

    [GeneratedRegex(@"\bDebugger\.(?:Break|Launch)\s*\(", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex CSharpDebugRegex();

    [GeneratedRegex(@"\bcatch\s*(?:\([^)]*\))?\s*\{\s*\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex EmptyCatchRegex();

    [GeneratedRegex(@"file:///", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex FileUriRegex();

    [GeneratedRegex(@"(?:[A-Za-z]:\\Users\\[^\\\s""'`]+\\|/Users/[A-Za-z0-9._-]+/|/home/[A-Za-z0-9._-]+/)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex LocalHomePathRegex();

    [GeneratedRegex(@"(?:^(?:Sure|Certainly|Of course),\s+here(?:\s+is|'s)\b|\[oaicite:[^\]]+\]|\bAs an AI language model\b)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex ChatLeftoverRegex();

    [GeneratedRegex(@"(?://|/\*|#|<!--)\s*(?:\.\.\.|…)\s*(?:existing|remaining|rest\s+of|unchanged|previous|other|omitted|more)\s+(?:code|file|implementation|logic|methods?|lines?|content|imports?|props?|styles?)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex TruncationPlaceholderRegex();

    [GeneratedRegex(@"(?:\[[^\]\r\n]{1,120}\]\(\s*\)|\bhref\s*=\s*[""'](?:#|javascript:void\(0\))[""'])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex BrokenEmptyLinkRegex();

    [GeneratedRegex(@"\bas\s+(?:unknown|any)\s+as\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex UnsafeTsCastRegex();

    public static async Task<AntiSlopScanReport> ScanWorkspaceDiffAsync(
        string workspaceRootPath,
        IGitContextService gitContextService,
        CancellationToken ct = default)
    {
        var unstaged = await gitContextService
            .ExecuteReadOnlyAsync(workspaceRootPath, "diff_unstaged", null, [], ct)
            .ConfigureAwait(false);
        if (unstaged.IsFailure &&
            string.Equals(unstaged.Error?.ErrorCode, HaspraErrorCodes.NotAGitRepository, StringComparison.Ordinal))
        {
            return new AntiSlopScanReport(false, 0, 0, []);
        }

        var staged = await gitContextService
            .ExecuteReadOnlyAsync(workspaceRootPath, "diff_staged", null, [], ct)
            .ConfigureAwait(false);

        var combined = string.Empty;
        if (unstaged.IsSuccess && !string.IsNullOrEmpty(unstaged.Value?.Output))
        {
            combined = unstaged.Value.Output;
        }

        if (staged.IsSuccess && !string.IsNullOrEmpty(staged.Value?.Output))
        {
            combined = string.IsNullOrEmpty(combined)
                ? staged.Value.Output
                : $"{combined}\n{staged.Value.Output}";
        }

        return ScanDiffText(combined, isGitRepository: true);
    }

    public static AntiSlopScanReport ScanDiffText(string? unifiedDiff, bool isGitRepository = true)
    {
        if (string.IsNullOrWhiteSpace(unifiedDiff))
        {
            return new AntiSlopScanReport(isGitRepository, 0, 0, []);
        }

        var findings = new List<AntiSlopFinding>();
        var scannedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var addedLinesScanned = 0;

        string? currentFile = null;
        var skipCurrentFile = false;
        var isTestFile = false;
        var currentLine = 0;

        var lines = unifiedDiff.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (var rawLine in lines)
        {
            if (rawLine.StartsWith("+++ ", StringComparison.Ordinal))
            {
                var pathPart = rawLine[4..].Trim();
                if (string.Equals(pathPart, "/dev/null", StringComparison.Ordinal))
                {
                    currentFile = null;
                    skipCurrentFile = true;
                    continue;
                }

                if (pathPart.StartsWith("b/", StringComparison.Ordinal))
                {
                    pathPart = pathPart[2..];
                }

                currentFile = pathPart;
                skipCurrentFile = ShouldSkipFile(currentFile);
                isTestFile = IsTestOrFixturePath(currentFile);
                if (!skipCurrentFile)
                {
                    scannedFiles.Add(currentFile);
                }

                continue;
            }

            if (rawLine.StartsWith("--- ", StringComparison.Ordinal) ||
                rawLine.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                continue;
            }

            if (rawLine.StartsWith("@@ ", StringComparison.Ordinal))
            {
                var hunkMatch = HunkHeaderRegex().Match(rawLine);
                if (hunkMatch.Success && int.TryParse(hunkMatch.Groups[1].Value, out var startLine))
                {
                    currentLine = startLine;
                }

                continue;
            }

            if (currentFile is null || skipCurrentFile)
            {
                continue;
            }

            if (rawLine.StartsWith('-'))
            {
                continue;
            }

            if (rawLine.StartsWith('+'))
            {
                var addedLine = rawLine[1..];
                addedLinesScanned++;

                if (!isTestFile && findings.Count < MaxFindings)
                {
                    InspectAddedLine(currentFile, currentLine, addedLine, findings);
                }

                currentLine++;
                continue;
            }

            if (rawLine.StartsWith(' '))
            {
                currentLine++;
            }
        }

        return new AntiSlopScanReport(isGitRepository, scannedFiles.Count, addedLinesScanned, findings);
    }

    private static void InspectAddedLine(
        string filePath,
        int lineNumber,
        string line,
        List<AntiSlopFinding> findings)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || line.Length > MaxRegexLineChars)
        {
            return;
        }

        var ext = Path.GetExtension(filePath);
        var isCommentLine = trimmed.StartsWith("//", StringComparison.Ordinal) ||
                            trimmed.StartsWith("/*", StringComparison.Ordinal) ||
                            trimmed.StartsWith('*');

        // 1. Objective Defect (ERROR): Local file:/// URI
        if (IsMatchSafe(FileUriRegex(), line) && !IsDocumentationExampleOfFileUri(trimmed))
        {
            AddFinding(findings, "ERROR", "local-file-uri", filePath, lineNumber, trimmed);
        }

        // 2. Objective Defect (ERROR): LLM chat leftovers (e.g., "Sure, here is...", "[oaicite:...]")
        if (IsMatchSafe(ChatLeftoverRegex(), trimmed))
        {
            AddFinding(findings, "ERROR", "chat-leftover", filePath, lineNumber, trimmed);
        }

        // 3. Objective Defect (ERROR): Truncation placeholder comments (MUST run BEFORE isCommentLine early return)
        if (IsMatchSafe(TruncationPlaceholderRegex(), trimmed))
        {
            AddFinding(findings, "ERROR", "truncation-placeholder", filePath, lineNumber, trimmed);
        }

        // 4. Objective Defect (ERROR): Broken empty Markdown links or placeholder href="#" / javascript:void(0)
        if (MarkupAndDocExtensions.Contains(ext) && IsMatchSafe(BrokenEmptyLinkRegex(), line))
        {
            AddFinding(findings, "ERROR", "broken-empty-link", filePath, lineNumber, trimmed);
        }

        // 5. Advisory (WARNING): Hardcoded local user-home directory path (fails under --strict)
        if (IsMatchSafe(LocalHomePathRegex(), line) && !isCommentLine)
        {
            AddFinding(findings, "WARNING", "local-home-path", filePath, lineNumber, trimmed);
        }

        if (isCommentLine)
        {
            return;
        }

        // 6. Advisory (WARNING): Stray debug statements in JS/TS/Svelte or C#
        if (JsTsExtensions.Contains(ext) && IsMatchSafe(JsDebugRegex(), line))
        {
            AddFinding(findings, "WARNING", "debug-statement", filePath, lineNumber, trimmed);
        }
        else if (CSharpExtensions.Contains(ext) && IsMatchSafe(CSharpDebugRegex(), line))
        {
            AddFinding(findings, "WARNING", "debug-statement", filePath, lineNumber, trimmed);
        }

        // 7. Advisory (WARNING): Empty catch block with no body/comment in C#/JS/TS/Svelte
        if ((CSharpExtensions.Contains(ext) || JsTsExtensions.Contains(ext)) && IsMatchSafe(EmptyCatchRegex(), line))
        {
            AddFinding(findings, "WARNING", "empty-catch", filePath, lineNumber, trimmed);
        }

        // 8. Advisory (WARNING): Chained unsafe TypeScript cast (as unknown as / as any as)
        if (TsExtensions.Contains(ext) && IsMatchSafe(UnsafeTsCastRegex(), line))
        {
            AddFinding(findings, "WARNING", "unsafe-ts-cast", filePath, lineNumber, trimmed);
        }
    }

    private static bool IsMatchSafe(Regex regex, string input)
    {
        try
        {
            return regex.IsMatch(input);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static void AddFinding(
        List<AntiSlopFinding> findings,
        string severity,
        string rule,
        string filePath,
        int lineNumber,
        string snippet)
    {
        if (findings.Count >= MaxFindings)
        {
            return;
        }

        var compact = snippet.Length > MaxSnippetChars
            ? snippet[..MaxSnippetChars] + "..."
            : snippet;
        findings.Add(new AntiSlopFinding(severity, rule, filePath, lineNumber, compact));
    }

    private static bool ShouldSkipFile(string path)
    {
        var normalized = path.Replace('\\', '/');
        var fileName = Path.GetFileName(normalized);
        if (SkippedFileNames.Contains(fileName))
        {
            return true;
        }

        return normalized.EndsWith(".min.js", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith(".min.css", StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith("assets/sdlc-pack/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTestOrFixturePath(string path)
    {
        var normalized = path.Replace('\\', '/');
        var fileName = Path.GetFileName(normalized);

        return normalized.StartsWith("tests/", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("/tests/", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("/__tests__/", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith("Tests.cs", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith("Test.cs", StringComparison.OrdinalIgnoreCase) ||
               fileName.Contains(".test.", StringComparison.OrdinalIgnoreCase) ||
               fileName.Contains(".spec.", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDocumentationExampleOfFileUri(string trimmedLine) =>
        trimmedLine.Contains("never", StringComparison.OrdinalIgnoreCase) ||
        trimmedLine.Contains("forbidden", StringComparison.OrdinalIgnoreCase) ||
        trimmedLine.Contains("jangan", StringComparison.OrdinalIgnoreCase);
}
