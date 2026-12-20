using System.Text;
using System.Text.RegularExpressions;
using Haspra.Core.Common;
using Microsoft.Extensions.Options;

namespace Haspra.Execution;

public sealed partial class OutlineExtractor(IOptions<HaspraOptions>? options = null) : IOutlineExtractor
{
    public const long DefaultMaxOutlineFileBytes = 2L * 1024 * 1024;
    public const int MaxOutlineLineChars = 32_768;
    public const int MaxRegexLineChars = 4_096;
    private const int RegexTimeoutMs = 100;

    private long MaxOutlineFileBytes =>
        Math.Max(1024L, options?.Value.SpillCache.MaxFileBytes ?? DefaultMaxOutlineFileBytes);

    [GeneratedRegex(
        @"^(?>[ \t]*)(?>(?:(?:public|private|protected|internal|static|sealed|abstract|partial|readonly|async|virtual|override|new)(?>[ \t]+))*)(class|interface|record|struct|enum)(?>[ \t]+)([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex CSharpTypeRegex();

    [GeneratedRegex(
        @"^(?>[ \t]*)(?>(?:(?:public|private|protected|internal|static|async|virtual|override|sealed|abstract|partial|readonly|new)(?>[ \t]+))*)(?<ret>(?>[A-Za-z_][A-Za-z0-9_<>\.\[\]\?]*(?:,(?>[ \t]*)[A-Za-z0-9_<>\.\[\]\?]+)*))(?>[ \t]+)(?<name>(?>[A-Za-z_][A-Za-z0-9_]*))(?>[ \t]*)\(",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex CSharpMethodRegex();

    [GeneratedRegex(
        @"^(?>[ \t]*)(?:export(?>[ \t]+))?(?:default(?>[ \t]+))?(?:async(?>[ \t]+))?(class|interface|type|enum|function)(?>[ \t]+)([A-Za-z_$][A-Za-z0-9_$]*)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex TsJsDeclRegex();

    [GeneratedRegex(
        @"^(?>[ \t]*)(?:export(?>[ \t]+))?const(?>[ \t]+)([A-Za-z_$][A-Za-z0-9_$]*)(?>[ \t]*)=(?>[ \t]*)(?:async(?>[ \t]*))?\(",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex TsJsArrowRegex();

    [GeneratedRegex(
        @"^((?>[ \t]*))(?:async(?>[ \t]+))?(def|class)(?>[ \t]+)([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex PythonDeclRegex();

    [GeneratedRegex(
        @"^(?>[ \t]*)CREATE(?>[ \t]+)(?:OR(?>[ \t]+)REPLACE(?>[ \t]+))?(?:TEMP(?:ORARY)?(?>[ \t]+))?(TABLE|VIEW|INDEX|PROCEDURE|FUNCTION|TRIGGER)(?>[ \t]+)(?:IF(?>[ \t]+)NOT(?>[ \t]+)EXISTS(?>[ \t]+))?([A-Za-z0-9_.\[\]""`]+)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex SqlDeclRegex();

    [GeneratedRegex(
        @"^(?>[ \t]*)""([^""]+)""(?>[ \t]*):",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex JsonKeyRegex();

    [GeneratedRegex(
        @"^((?>[A-Za-z0-9_.-]+))(?>[ \t]*):",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex YamlKeyRegex();

    [GeneratedRegex(
        @"^(?>[ \t]*)<(script|style|section|main|header|footer|div|form)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: RegexTimeoutMs)]
    private static partial Regex MarkupBlockRegex();

    public async Task<Result<OutlineFileDto>> ExtractOutlineAsync(
        string workspaceRootPath, string relativePath, string resolvedFullPath, CancellationToken ct = default)
    {
        var language = DetectLanguage(Path.GetExtension(resolvedFullPath).ToLowerInvariant());
        var lines = await ReadBoundedLinesAsync(resolvedFullPath, MaxOutlineFileBytes, ct).ConfigureAwait(false);
        var symbols = language switch
        {
            "csharp" => ExtractBraceLanguage(lines, isCSharp: true),
            "typescript" or "javascript" => ExtractBraceLanguage(lines, isCSharp: false),
            "python" => ExtractPython(lines),
            "sql" => ExtractSql(lines),
            "json" => ExtractJson(lines),
            "yaml" => ExtractYaml(lines),
            "svelte" or "html" or "razor" => ExtractMarkup(lines),
            _ => ExtractBraceLanguage(lines, isCSharp: false)
        };
        return Result<OutlineFileDto>.Success(new OutlineFileDto(relativePath, language, symbols));
    }

    internal static async Task<List<string>> ReadBoundedLinesAsync(
        string fullPath,
        long maxBytes,
        CancellationToken ct)
    {
        var lines = new List<string>();
        if (maxBytes <= 0)
        {
            return lines;
        }

        await using var fs = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 8192,
            useAsync: true);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        var buffer = new char[4096];
        var lineBuilder = new StringBuilder();
        long totalBytesRead = 0;
        var pendingCr = false;
        var hasCharsInCurrentLine = false;
        char? pendingHighSurrogate = null;
        var budgetExhausted = false;

        while (!budgetExhausted && totalBytesRead < maxBytes)
        {
            ct.ThrowIfCancellationRequested();
            var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0)
            {
                if (pendingHighSurrogate.HasValue)
                {
                    if (totalBytesRead + 3 <= maxBytes)
                    {
                        pendingCr = false;
                        hasCharsInCurrentLine = true;
                        if (lineBuilder.Length < MaxOutlineLineChars)
                        {
                            lineBuilder.Append(pendingHighSurrogate.Value);
                        }
                        totalBytesRead += 3;
                    }

                    pendingHighSurrogate = null;
                }
                break;
            }

            var i = 0;
            if (pendingHighSurrogate.HasValue)
            {
                var high = pendingHighSurrogate.Value;
                pendingHighSurrogate = null;

                if (char.IsLowSurrogate(buffer[0]))
                {
                    var low = buffer[0];
                    i = 1;
                    if (totalBytesRead + 4 > maxBytes)
                    {
                        budgetExhausted = true;
                        break;
                    }

                    totalBytesRead += 4;
                    pendingCr = false;
                    hasCharsInCurrentLine = true;
                    if (lineBuilder.Length + 2 <= MaxOutlineLineChars)
                    {
                        lineBuilder.Append(high);
                        lineBuilder.Append(low);
                    }
                }
                else
                {
                    if (totalBytesRead + 3 > maxBytes)
                    {
                        budgetExhausted = true;
                        break;
                    }

                    totalBytesRead += 3;
                    pendingCr = false;
                    hasCharsInCurrentLine = true;
                    if (lineBuilder.Length < MaxOutlineLineChars)
                    {
                        lineBuilder.Append(high);
                    }
                }
            }

            for (; i < read; i++)
            {
                var ch = buffer[i];

                if (char.IsHighSurrogate(ch))
                {
                    if (i + 1 < read)
                    {
                        if (char.IsLowSurrogate(buffer[i + 1]))
                        {
                            if (totalBytesRead + 4 > maxBytes)
                            {
                                budgetExhausted = true;
                                break;
                            }

                            totalBytesRead += 4;
                            pendingCr = false;
                            hasCharsInCurrentLine = true;
                            if (lineBuilder.Length + 2 <= MaxOutlineLineChars)
                            {
                                lineBuilder.Append(ch);
                                lineBuilder.Append(buffer[i + 1]);
                            }
                            i++;
                            continue;
                        }
                    }
                    else
                    {
                        if (totalBytesRead + 4 > maxBytes)
                        {
                            budgetExhausted = true;
                            break;
                        }

                        pendingHighSurrogate = ch;
                        continue;
                    }
                }

                if (ch == '\r')
                {
                    if (totalBytesRead + 1 > maxBytes)
                    {
                        budgetExhausted = true;
                        break;
                    }

                    totalBytesRead += 1;
                    lines.Add(lineBuilder.ToString());
                    lineBuilder.Clear();
                    hasCharsInCurrentLine = false;
                    pendingCr = true;
                    continue;
                }

                if (ch == '\n')
                {
                    if (totalBytesRead + 1 > maxBytes)
                    {
                        budgetExhausted = true;
                        break;
                    }

                    totalBytesRead += 1;
                    if (pendingCr)
                    {
                        pendingCr = false;
                        continue;
                    }

                    lines.Add(lineBuilder.ToString());
                    lineBuilder.Clear();
                    hasCharsInCurrentLine = false;
                    continue;
                }

                var charBytes = GetBmpUtf8ByteLength(ch);
                if (totalBytesRead + charBytes > maxBytes)
                {
                    budgetExhausted = true;
                    break;
                }

                totalBytesRead += charBytes;
                pendingCr = false;
                hasCharsInCurrentLine = true;
                if (lineBuilder.Length < MaxOutlineLineChars)
                {
                    lineBuilder.Append(ch);
                }
            }
        }

        if (hasCharsInCurrentLine)
        {
            lines.Add(lineBuilder.ToString());
        }

        return lines;
    }

    private static int GetBmpUtf8ByteLength(char ch) =>
        ch <= 0x7F ? 1 : (ch <= 0x7FF ? 2 : 3);

    private static bool TryMatchSafe(Regex regex, string line, out Match match)
    {
        if (line.Length > MaxRegexLineChars)
        {
            match = Match.Empty;
            return false;
        }

        try
        {
            match = regex.Match(line);
            return match.Success;
        }
        catch (RegexMatchTimeoutException)
        {
            match = Match.Empty;
            return false;
        }
    }

    private static string DetectLanguage(string ext) => ext switch
    {
        ".cs" => "csharp", ".ts" or ".tsx" => "typescript", ".js" or ".jsx" or ".mjs" or ".cjs" => "javascript",
        ".svelte" => "svelte", ".html" or ".htm" => "html", ".razor" or ".cshtml" => "razor",
        ".sql" => "sql", ".py" => "python", ".json" => "json", ".yml" or ".yaml" => "yaml", _ => "text"
    };

    private static List<OutlineSymbolDto> ExtractBraceLanguage(IReadOnlyList<string> lines, bool isCSharp)
    {
        var results = new List<OutlineSymbolDto>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (isCSharp)
            {
                if (TryMatchSafe(CSharpTypeRegex(), line, out var tm))
                {
                    results.Add(new OutlineSymbolDto(tm.Groups[2].Value, tm.Groups[1].Value, i + 1, FindBraceBlockEnd(lines, i) + 1));
                    continue;
                }

                if (TryMatchSafe(CSharpMethodRegex(), line, out var mm))
                {
                    var returnType = mm.Groups["ret"].Value;
                    var methodName = mm.Groups["name"].Value;
                    if (!IsNonReturnTypeKeyword(returnType) && !IsControlKeyword(methodName))
                    {
                        results.Add(new OutlineSymbolDto(methodName, "method", i + 1, FindBraceBlockEnd(lines, i) + 1));
                    }
                }
            }
            else
            {
                if (TryMatchSafe(TsJsDeclRegex(), line, out var dm))
                {
                    results.Add(new OutlineSymbolDto(dm.Groups[2].Value, dm.Groups[1].Value, i + 1, FindBraceBlockEnd(lines, i) + 1));
                    continue;
                }

                if (TryMatchSafe(TsJsArrowRegex(), line, out var am))
                {
                    results.Add(new OutlineSymbolDto(am.Groups[1].Value, "function", i + 1, FindBraceBlockEnd(lines, i) + 1));
                }
            }
        }
        return results;
    }

    private static List<OutlineSymbolDto> ExtractPython(IReadOnlyList<string> lines)
    {
        var results = new List<OutlineSymbolDto>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (!TryMatchSafe(PythonDeclRegex(), lines[i], out var m)) continue;
            var indent = m.Groups[1].Value.Length;
            var end = i;
            for (var j = i + 1; j < lines.Count; j++)
            {
                if (string.IsNullOrWhiteSpace(lines[j])) continue;
                if (lines[j].TakeWhile(c => c == ' ' || c == '\t').Count() <= indent) break;
                end = j;
            }
            results.Add(new OutlineSymbolDto(m.Groups[3].Value, m.Groups[2].Value, i + 1, end + 1));
        }
        return results;
    }

    private static List<OutlineSymbolDto> ExtractSql(IReadOnlyList<string> lines)
    {
        var results = new List<OutlineSymbolDto>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (!TryMatchSafe(SqlDeclRegex(), lines[i], out var m)) continue;
            var end = i;
            for (var j = i; j < lines.Count; j++) { end = j; if (lines[j].Contains(';')) break; }
            results.Add(new OutlineSymbolDto(m.Groups[2].Value, m.Groups[1].Value.ToLowerInvariant(), i + 1, end + 1));
        }
        return results;
    }

    private static List<OutlineSymbolDto> ExtractJson(IReadOnlyList<string> lines)
    {
        var results = new List<OutlineSymbolDto>();
        var depth = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (depth == 1)
            {
                if (TryMatchSafe(JsonKeyRegex(), line, out var m))
                {
                    var end = line.Contains('{') || line.Contains('[') ? FindJsonBlockEnd(lines, i) : i;
                    results.Add(new OutlineSymbolDto(m.Groups[1].Value, "property", i + 1, end + 1));
                }
            }
            foreach (var ch in line) { if (ch is '{' or '[') depth++; else if (ch is '}' or ']') depth = Math.Max(0, depth - 1); }
        }
        return results;
    }

    private static int FindJsonBlockEnd(IReadOnlyList<string> lines, int startIdx)
    {
        var depth = 0;
        var seenOpen = false;
        var inString = false;
        var escaped = false;

        for (var i = startIdx; i < lines.Count; i++)
        {
            foreach (var ch in lines[i])
            {
                if (escaped) { escaped = false; continue; }
                if (ch == '\\' && inString) { escaped = true; continue; }
                if (ch == '"') { inString = !inString; continue; }
                if (inString) continue;

                if (ch is '{' or '[') { depth++; seenOpen = true; }
                else if (ch is '}' or ']')
                {
                    depth--;
                    if (seenOpen && depth <= 0) return i;
                }
            }
        }
        return startIdx;
    }

    private static List<OutlineSymbolDto> ExtractYaml(IReadOnlyList<string> lines)
    {
        var results = new List<OutlineSymbolDto>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (TryMatchSafe(YamlKeyRegex(), lines[i], out var m))
            {
                results.Add(new OutlineSymbolDto(m.Groups[1].Value, "key", i + 1, i + 1));
            }
        }
        return results;
    }

    private static List<OutlineSymbolDto> ExtractMarkup(IReadOnlyList<string> lines)
    {
        var results = new List<OutlineSymbolDto>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (!TryMatchSafe(MarkupBlockRegex(), lines[i], out var m)) continue;
            var tag = m.Groups[1].Value.ToLowerInvariant();
            var end = i;
            for (var j = i; j < lines.Count; j++) { end = j; if (lines[j].Contains($"</{tag}>", StringComparison.OrdinalIgnoreCase)) break; }
            results.Add(new OutlineSymbolDto($"<{tag}>", "block", i + 1, end + 1));
        }
        return results;
    }

    private static int FindBraceBlockEnd(IReadOnlyList<string> lines, int startIdx)
    {
        var depth = 0;
        var seenOpen = false;
        for (var i = startIdx; i < lines.Count; i++)
        {
            foreach (var ch in lines[i])
            {
                if (ch == '{') { depth++; seenOpen = true; }
                else if (ch == '}') { depth--; if (seenOpen && depth <= 0) return i; }
            }
            if (!seenOpen && lines[i].TrimEnd().EndsWith(';')) return i;
        }
        return startIdx;
    }

    private static bool IsControlKeyword(string name) =>
        name is "if" or "for" or "foreach" or "while" or "switch" or "catch" or "using" or "lock" or "return" or "new";

    private static bool IsNonReturnTypeKeyword(string returnType) =>
        returnType is "return" or "await" or "throw" or "yield" or "case" or "else" or "new"
            or "using" or "lock" or "catch" or "if" or "for" or "foreach" or "while" or "switch"
            or "namespace" or "class" or "interface" or "record" or "struct" or "enum";
}
