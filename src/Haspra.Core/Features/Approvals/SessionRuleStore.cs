using System.ComponentModel;
using Haspra.Core.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Haspra.Core.Features.Approvals;

public sealed class SessionRuleStore(
    IHaspraEventBroadcaster broadcaster,
    ILogger<SessionRuleStore> logger,
    IOptions<HaspraOptions>? options = null) : ISessionRuleStore
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private readonly object _sync = new();
    private readonly List<MutableSessionRule> _rules = [];

    [EditorBrowsable(EditorBrowsableState.Never)]
    public Func<DateTime> UtcNowProvider { get; set; } = static () => DateTime.UtcNow;

    private int GetTtlMinutes() => Math.Clamp(options?.Value.SessionRuleTtlMinutes ?? 60, 5, 1440);

    public IReadOnlyList<SessionRuleDto> GetRules()
    {
        List<SessionRuleDto> snapshot;
        bool pruned;
        lock (_sync)
        {
            pruned = PruneExpiredLocked(UtcNowProvider());
            snapshot = _rules.Select(r => r.ToDto()).ToList();
        }

        if (pruned)
        {
            _ = SafeBroadcastAsync(snapshot, CancellationToken.None);
        }

        return snapshot;
    }

    public async Task<SessionRuleDto> AddRuleAsync(
        string tool,
        string workspace,
        string pattern,
        string label,
        CancellationToken ct = default)
    {
        var normalizedTool = (tool ?? string.Empty).Trim().ToLowerInvariant();
        var normalizedWorkspace = (workspace ?? string.Empty).Trim();
        var normalizedPattern = NormalizePattern(normalizedTool, pattern);

        if (!IsValidPattern(normalizedTool, normalizedPattern))
        {
            throw new ArgumentException($"Invalid session rule pattern '{pattern}' for tool '{tool}'.", nameof(pattern));
        }

        var nowUtc = UtcNowProvider();
        var expiresAtUtc = nowUtc.AddMinutes(GetTtlMinutes());

        SessionRuleDto resultDto;
        List<SessionRuleDto> snapshot;
        lock (_sync)
        {
            PruneExpiredLocked(nowUtc);

            var existing = _rules.FirstOrDefault(r =>
                string.Equals(r.Tool, normalizedTool, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.Workspace, normalizedWorkspace, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.Pattern, normalizedPattern, PathComparison));

            if (existing is not null)
            {
                existing.ExpiresAtUtc = expiresAtUtc;
                resultDto = existing.ToDto();
                snapshot = _rules.Select(r => r.ToDto()).ToList();
            }
            else
            {
                var rule = new MutableSessionRule(
                    Id: "sr_" + Guid.NewGuid().ToString("N")[..10],
                    Tool: normalizedTool,
                    Workspace: normalizedWorkspace,
                    Pattern: normalizedPattern,
                    Label: string.IsNullOrWhiteSpace(label) ? normalizedPattern : label.Trim(),
                    CreatedUtc: nowUtc.ToString("O"),
                    ExpiresAtUtc: expiresAtUtc);
                _rules.Add(rule);
                resultDto = rule.ToDto();
                snapshot = _rules.Select(r => r.ToDto()).ToList();
            }
        }

        await SafeBroadcastAsync(snapshot, ct).ConfigureAwait(false);
        return resultDto;
    }

    public SessionRuleDto? TryMatchApplyEdits(
        string workspace,
        IReadOnlyList<string> relativePaths,
        bool containsDelete)
    {
        // Delete operations and high-risk build/manifest files NEVER match session rules
        // (spec: dir:<prefix>/* and workspace:* exclude delete and build/manifest files)
        if (containsDelete || relativePaths is null || relativePaths.Count == 0)
        {
            return null;
        }

        var normalizedPaths = relativePaths
            .Select(NormalizeRelativePath)
            .Where(p => !string.IsNullOrEmpty(p))
            .ToList();
        if (normalizedPaths.Count == 0 || Gate3PolicyEvaluator.ContainsHighRiskBuildOrManifestFile(normalizedPaths))
        {
            return null;
        }

        List<SessionRuleDto>? updatedSnapshot = null;
        SessionRuleDto? primaryMatched = null;

        lock (_sync)
        {
            var pruned = PruneExpiredLocked(UtcNowProvider());

            var wsRules = _rules
                .Where(r =>
                    string.Equals(r.Tool, "apply_edits", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(r.Workspace, workspace, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (wsRules.Count == 0)
            {
                if (pruned)
                {
                    updatedSnapshot = _rules.Select(r => r.ToDto()).ToList();
                }
            }
            else
            {
                var matchedRules = new HashSet<MutableSessionRule>();
                var allMatched = true;
                foreach (var relPath in normalizedPaths)
                {
                    var matchingRule = wsRules.FirstOrDefault(r => MatchesEditPath(r.Pattern, relPath));
                    if (matchingRule is null)
                    {
                        // Multi-file batch requires ALL files to match at least one active rule
                        allMatched = false;
                        break;
                    }

                    matchedRules.Add(matchingRule);
                }

                if (allMatched && matchedRules.Count > 0)
                {
                    foreach (var rule in matchedRules)
                    {
                        rule.HitCount++;
                    }

                    primaryMatched = matchedRules.First().ToDto();
                    updatedSnapshot = _rules.Select(r => r.ToDto()).ToList();
                }
                else if (pruned)
                {
                    updatedSnapshot = _rules.Select(r => r.ToDto()).ToList();
                }
            }
        }

        if (updatedSnapshot is not null)
        {
            _ = SafeBroadcastAsync(updatedSnapshot, CancellationToken.None);
        }

        return primaryMatched;
    }

    public SessionRuleDto? TryMatchRunChecks(
        string workspace,
        string? preset,
        string? executable,
        IReadOnlyList<string>? arguments)
    {
        var isSafeCommand = Gate3PolicyEvaluator.IsSafeRunChecksCommand(preset, executable, arguments);
        List<SessionRuleDto>? updatedSnapshot = null;
        SessionRuleDto? matchedDto = null;

        lock (_sync)
        {
            var pruned = PruneExpiredLocked(UtcNowProvider());
            if (!isSafeCommand)
            {
                if (pruned)
                {
                    updatedSnapshot = _rules.Select(r => r.ToDto()).ToList();
                }
            }
            else
            {
                var wsRules = _rules
                    .Where(r =>
                        string.Equals(r.Tool, "run_checks", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(r.Workspace, workspace, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                var match = wsRules.FirstOrDefault(r => MatchesCheckCommand(r.Pattern, preset, executable, arguments));
                if (match is not null)
                {
                    match.HitCount++;
                    matchedDto = match.ToDto();
                    updatedSnapshot = _rules.Select(r => r.ToDto()).ToList();
                }
                else if (pruned)
                {
                    updatedSnapshot = _rules.Select(r => r.ToDto()).ToList();
                }
            }
        }

        if (updatedSnapshot is not null)
        {
            _ = SafeBroadcastAsync(updatedSnapshot, CancellationToken.None);
        }

        return matchedDto;
    }

    public async Task<bool> RemoveRuleAsync(string id, CancellationToken ct = default)
    {
        List<SessionRuleDto>? snapshot = null;
        lock (_sync)
        {
            var idx = _rules.FindIndex(r => string.Equals(r.Id, id, StringComparison.Ordinal));
            if (idx < 0)
            {
                return false;
            }

            _rules.RemoveAt(idx);
            snapshot = _rules.Select(r => r.ToDto()).ToList();
        }

        await SafeBroadcastAsync(snapshot, ct).ConfigureAwait(false);
        return true;
    }

    public async Task<int> RemoveRulesForWorkspaceAsync(string workspace, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(workspace)) return 0;

        var target = workspace.Trim();
        int removed;
        List<SessionRuleDto>? snapshot = null;
        lock (_sync)
        {
            removed = _rules.RemoveAll(r => string.Equals(r.Workspace, target, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                snapshot = _rules.Select(r => r.ToDto()).ToList();
            }
        }

        if (snapshot is not null)
        {
            await SafeBroadcastAsync(snapshot, ct).ConfigureAwait(false);
        }

        return removed;
    }

    public async Task ClearAllAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            _rules.Clear();
        }

        await SafeBroadcastAsync([], ct).ConfigureAwait(false);
    }

    public static bool IsValidPattern(string tool, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return false;

        if (string.Equals(tool, "apply_edits", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(pattern, "workspace:*", StringComparison.Ordinal)) return true;
            if (pattern.StartsWith("dir:", StringComparison.Ordinal) &&
                pattern.EndsWith("/*", StringComparison.Ordinal) &&
                pattern.Length > "dir:/*".Length)
            {
                var prefix = pattern["dir:".Length..^2];
                return !string.IsNullOrWhiteSpace(prefix) && !prefix.Contains("..", StringComparison.Ordinal);
            }

            return false;
        }

        if (string.Equals(tool, "run_checks", StringComparison.OrdinalIgnoreCase))
        {
            if (!pattern.StartsWith("cmd:", StringComparison.Ordinal)) return false;
            var body = pattern["cmd:".Length..].Trim();
            if (string.IsNullOrWhiteSpace(body)) return false;

            var tokens = body.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 1)
            {
                return string.Equals(tokens[0], "verify_gate", StringComparison.OrdinalIgnoreCase);
            }

            if (tokens.Length < 2 || tokens[1].StartsWith('-'))
            {
                return false;
            }

            if (string.Equals(tokens[0], "npm", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(tokens[1], "run", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(tokens[1], "run-script", StringComparison.OrdinalIgnoreCase)))
            {
                return tokens.Length >= 3 && !tokens[2].StartsWith('-');
            }

            return true;
        }

        return false;
    }

    private static string NormalizePattern(string tool, string rawPattern)
    {
        var trimmed = (rawPattern ?? string.Empty).Trim();
        if (string.Equals(tool, "apply_edits", StringComparison.OrdinalIgnoreCase) &&
            trimmed.StartsWith("dir:", StringComparison.OrdinalIgnoreCase))
        {
            var rest = trimmed[4..].Replace('\\', '/').TrimStart('/');
            if (rest.EndsWith("/*", StringComparison.Ordinal))
            {
                var prefix = rest[..^2].TrimEnd('/');
                return $"dir:{prefix}/*";
            }

            return $"dir:{rest.TrimEnd('/')}/*";
        }

        if (string.Equals(tool, "run_checks", StringComparison.OrdinalIgnoreCase) &&
            trimmed.StartsWith("cmd:", StringComparison.OrdinalIgnoreCase))
        {
            var tokens = trimmed[4..].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return "cmd:" + string.Join(' ', tokens);
        }

        return trimmed;
    }

    private static bool MatchesEditPath(string pattern, string normalizedRelPath)
    {
        if (string.Equals(pattern, "workspace:*", StringComparison.Ordinal))
        {
            return true;
        }

        if (pattern.StartsWith("dir:", StringComparison.Ordinal) && pattern.EndsWith("/*", StringComparison.Ordinal))
        {
            var prefix = pattern["dir:".Length..^2].Trim('/');
            if (prefix.Length == 0) return false;
            return normalizedRelPath.StartsWith(prefix + "/", PathComparison);
        }

        return false;
    }

    private static bool MatchesCheckCommand(
        string pattern,
        string? preset,
        string? executable,
        IReadOnlyList<string>? arguments)
    {
        if (!pattern.StartsWith("cmd:", StringComparison.Ordinal))
        {
            return false;
        }

        var ruleTokens = pattern["cmd:".Length..]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (ruleTokens.Length == 0)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(preset))
        {
            return ruleTokens.Length == 1 &&
                   string.Equals(ruleTokens[0], preset.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        if (string.IsNullOrWhiteSpace(executable))
        {
            return false;
        }

        if (!string.Equals(ruleTokens[0], executable.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var args = arguments ?? [];
        if (args.Count < ruleTokens.Length - 1)
        {
            return false;
        }

        for (var i = 1; i < ruleTokens.Length; i++)
        {
            if (!string.Equals(ruleTokens[i], args[i - 1], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static string NormalizeRelativePath(string path)
    {
        var normalized = (path ?? string.Empty).Replace('\\', '/').Trim();
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return normalized.TrimStart('/');
    }

    private async Task SafeBroadcastAsync(IReadOnlyList<SessionRuleDto> rules, CancellationToken ct)
    {
        try
        {
            await broadcaster.PublishAsync("session_rules_updated", rules, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to broadcast session_rules_updated.");
        }
    }

    private bool PruneExpiredLocked(DateTime nowUtc)
    {
        var removed = _rules.RemoveAll(r => r.ExpiresAtUtc <= nowUtc);
        return removed > 0;
    }

    private sealed class MutableSessionRule(
        string Id,
        string Tool,
        string Workspace,
        string Pattern,
        string Label,
        string CreatedUtc,
        DateTime ExpiresAtUtc)
    {
        public string Id { get; } = Id;
        public string Tool { get; } = Tool;
        public string Workspace { get; } = Workspace;
        public string Pattern { get; } = Pattern;
        public string Label { get; } = Label;
        public string CreatedUtc { get; } = CreatedUtc;
        public DateTime ExpiresAtUtc { get; set; } = ExpiresAtUtc;
        public int HitCount { get; set; }

        public SessionRuleDto ToDto() => new(Id, Tool, Workspace, Pattern, Label, CreatedUtc, HitCount, ExpiresAtUtc.ToString("O"));
    }
}
