using System.Text.RegularExpressions;
using Haspra.Core.Common;

namespace Haspra.Execution;

public sealed partial class OutlineExtractor : IOutlineExtractor
{
    [GeneratedRegex(@"^\s*(?:public|private|protected|internal|static|sealed|abstract|partial|readonly|async|virtual|override|new|\s)*(class|interface|record|struct|enum)\s+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled)]
    private static partial Regex CSharpTypeRegex();

    [GeneratedRegex(@"^\s*(?:public|private|protected|internal|static|async|virtual|override|sealed|new|\s)+[A-Za-z0-9_<>,\.\[\]\?\s]+\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(", RegexOptions.Compiled)]
    private static partial Regex CSharpMethodRegex();

    [GeneratedRegex(@"^\s*(?:export\s+)?(?:default\s+)?(?:async\s+)?(class|interface|type|enum|function)\s+([A-Za-z_$][A-Za-z0-9_$]*)", RegexOptions.Compiled)]
    private static partial Regex TsJsDeclRegex();

    [GeneratedRegex(@"^\s*(?:export\s+)?const\s+([A-Za-z_$][A-Za-z0-9_$]*)\s*=\s*(?:async\s*)?\(", RegexOptions.Compiled)]
    private static partial Regex TsJsArrowRegex();

    [GeneratedRegex(@"^(\s*)(?:async\s+)?(def|class)\s+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled)]
    private static partial Regex PythonDeclRegex();

    [GeneratedRegex(@"^\s*CREATE\s+(?:OR\s+REPLACE\s+)?(?:TEMP(?:ORARY)?\s+)?(TABLE|VIEW|INDEX|PROCEDURE|FUNCTION|TRIGGER)\s+(?:IF\s+NOT\s+EXISTS\s+)?([A-Za-z0-9_.\[\]""`]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex SqlDeclRegex();

    [GeneratedRegex(@"^\s*""([^""]+)""\s*:", RegexOptions.Compiled)]
    private static partial Regex JsonKeyRegex();

    [GeneratedRegex(@"^([A-Za-z0-9_.-]+)\s*:", RegexOptions.Compiled)]
    private static partial Regex YamlKeyRegex();

    [GeneratedRegex(@"^\s*<(script|style|section|main|header|footer|div|form)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex MarkupBlockRegex();

    public async Task<Result<OutlineFileDto>> ExtractOutlineAsync(
        string workspaceRootPath, string relativePath, string resolvedFullPath, CancellationToken ct = default)
    {
        var language = DetectLanguage(Path.GetExtension(resolvedFullPath).ToLowerInvariant());
        var lines = await File.ReadAllLinesAsync(resolvedFullPath, ct).ConfigureAwait(false);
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

    private static string DetectLanguage(string ext) => ext switch
    {
        ".cs" => "csharp", ".ts" or ".tsx" => "typescript", ".js" or ".jsx" or ".mjs" or ".cjs" => "javascript",
        ".svelte" => "svelte", ".html" or ".htm" => "html", ".razor" or ".cshtml" => "razor",
        ".sql" => "sql", ".py" => "python", ".json" => "json", ".yml" or ".yaml" => "yaml", _ => "text"
    };

    private static List<OutlineSymbolDto> ExtractBraceLanguage(string[] lines, bool isCSharp)
    {
        var results = new List<OutlineSymbolDto>();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (isCSharp)
            {
                var tm = CSharpTypeRegex().Match(line);
                if (tm.Success) { results.Add(new OutlineSymbolDto(tm.Groups[2].Value, tm.Groups[1].Value, i + 1, FindBraceBlockEnd(lines, i) + 1)); continue; }
                var mm = CSharpMethodRegex().Match(line);
                if (mm.Success && !IsControlKeyword(mm.Groups[1].Value))
                    results.Add(new OutlineSymbolDto(mm.Groups[1].Value, "method", i + 1, FindBraceBlockEnd(lines, i) + 1));
            }
            else
            {
                var dm = TsJsDeclRegex().Match(line);
                if (dm.Success) { results.Add(new OutlineSymbolDto(dm.Groups[2].Value, dm.Groups[1].Value, i + 1, FindBraceBlockEnd(lines, i) + 1)); continue; }
                var am = TsJsArrowRegex().Match(line);
                if (am.Success) results.Add(new OutlineSymbolDto(am.Groups[1].Value, "function", i + 1, FindBraceBlockEnd(lines, i) + 1));
            }
        }
        return results;
    }

    private static List<OutlineSymbolDto> ExtractPython(string[] lines)
    {
        var results = new List<OutlineSymbolDto>();
        for (var i = 0; i < lines.Length; i++)
        {
            var m = PythonDeclRegex().Match(lines[i]);
            if (!m.Success) continue;
            var indent = m.Groups[1].Value.Length;
            var end = i;
            for (var j = i + 1; j < lines.Length; j++)
            {
                if (string.IsNullOrWhiteSpace(lines[j])) continue;
                if (lines[j].TakeWhile(c => c == ' ' || c == '\t').Count() <= indent) break;
                end = j;
            }
            results.Add(new OutlineSymbolDto(m.Groups[3].Value, m.Groups[2].Value, i + 1, end + 1));
        }
        return results;
    }

    private static List<OutlineSymbolDto> ExtractSql(string[] lines)
    {
        var results = new List<OutlineSymbolDto>();
        for (var i = 0; i < lines.Length; i++)
        {
            var m = SqlDeclRegex().Match(lines[i]);
            if (!m.Success) continue;
            var end = i;
            for (var j = i; j < lines.Length; j++) { end = j; if (lines[j].Contains(';')) break; }
            results.Add(new OutlineSymbolDto(m.Groups[2].Value, m.Groups[1].Value.ToLowerInvariant(), i + 1, end + 1));
        }
        return results;
    }

    private static List<OutlineSymbolDto> ExtractJson(string[] lines)
    {
        var results = new List<OutlineSymbolDto>();
        var depth = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (depth == 1)
            {
                var m = JsonKeyRegex().Match(line);
                if (m.Success)
                {
                    var end = line.Contains('{') || line.Contains('[') ? FindJsonBlockEnd(lines, i) : i;
                    results.Add(new OutlineSymbolDto(m.Groups[1].Value, "property", i + 1, end + 1));
                }
            }
            foreach (var ch in line) { if (ch is '{' or '[') depth++; else if (ch is '}' or ']') depth = Math.Max(0, depth - 1); }
        }
        return results;
    }

    private static int FindJsonBlockEnd(string[] lines, int startIdx)
    {
        var depth = 0;
        var seenOpen = false;
        var inString = false;
        var escaped = false;

        for (var i = startIdx; i < lines.Length; i++)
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

    private static List<OutlineSymbolDto> ExtractYaml(string[] lines)
    {
        var results = new List<OutlineSymbolDto>();
        for (var i = 0; i < lines.Length; i++)
        {
            var m = YamlKeyRegex().Match(lines[i]);
            if (m.Success) results.Add(new OutlineSymbolDto(m.Groups[1].Value, "key", i + 1, i + 1));
        }
        return results;
    }

    private static List<OutlineSymbolDto> ExtractMarkup(string[] lines)
    {
        var results = new List<OutlineSymbolDto>();
        for (var i = 0; i < lines.Length; i++)
        {
            var m = MarkupBlockRegex().Match(lines[i]);
            if (!m.Success) continue;
            var tag = m.Groups[1].Value.ToLowerInvariant();
            var end = i;
            for (var j = i; j < lines.Length; j++) { end = j; if (lines[j].Contains($"</{tag}>", StringComparison.OrdinalIgnoreCase)) break; }
            results.Add(new OutlineSymbolDto($"<{tag}>", "block", i + 1, end + 1));
        }
        return results;
    }

    private static int FindBraceBlockEnd(string[] lines, int startIdx)
    {
        var depth = 0;
        var seenOpen = false;
        for (var i = startIdx; i < lines.Length; i++)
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
}
