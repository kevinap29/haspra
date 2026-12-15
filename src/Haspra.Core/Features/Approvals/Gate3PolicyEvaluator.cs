using Haspra.Core.Common;

namespace Haspra.Core.Features.Approvals;

public static class Gate3PolicyEvaluator
{
    private static readonly HashSet<string> SafeNpmRunScripts = new(StringComparer.OrdinalIgnoreCase)
    {
        "check",
        "lint",
        "test",
        "build"
    };

    /// <summary>
    /// Computes effective auto-approve mode respecting Workspace.AutoApproveOverride:
    /// AlwaysAsk -> "off"; Safe -> caps "full" down to "safe"; FollowGlobal -> inherits globalMode.
    /// </summary>
    public static string ComputeEffectiveAutoApproveMode(string globalMode, string workspaceOverride)
    {
        var globalNorm = (globalMode ?? "off").Trim().ToLowerInvariant();
        if (globalNorm is not ("off" or "safe" or "full"))
        {
            globalNorm = "off";
        }

        var overrideNorm = (workspaceOverride ?? "FollowGlobal").Trim();
        if (string.Equals(overrideNorm, "AlwaysAsk", StringComparison.OrdinalIgnoreCase))
        {
            return "off";
        }

        if (string.Equals(overrideNorm, "Safe", StringComparison.OrdinalIgnoreCase))
        {
            return globalNorm == "full" ? "safe" : globalNorm;
        }

        return globalNorm;
    }

    /// <summary>
    /// Spec Section 4 Gate 3 Safe Allowlist for run_checks:
    /// preset verify_gate, dotnet build, dotnet test, dotnet format --verify-no-changes,
    /// npm run check|lint|test|build (or npm test).
    /// All other commands (including freeform node/python scripts) are High Risk (Manual Only in Safe Mode).
    /// </summary>
    public static bool IsSafeRunChecksCommand(
        string? preset,
        string? executable,
        IReadOnlyList<string>? arguments)
    {
        if (string.Equals(preset?.Trim(), "verify_gate", StringComparison.Ordinal))
        {
            return true;
        }

        var exe = (executable ?? string.Empty).Trim().ToLowerInvariant();
        var args = arguments ?? [];

        if (exe == "dotnet")
        {
            if (args.Count == 0) return false;
            var sub = args[0].Trim().ToLowerInvariant();
            if (sub is "build" or "test")
            {
                return true;
            }

            if (sub == "format")
            {
                return args.Any(a => string.Equals(a, "--verify-no-changes", StringComparison.OrdinalIgnoreCase));
            }

            return false;
        }

        if (exe == "npm")
        {
            if (args.Count == 0) return false;
            var sub = args[0].Trim().ToLowerInvariant();
            if (sub == "test")
            {
                return true;
            }

            if (sub == "run" && args.Count >= 2)
            {
                return SafeNpmRunScripts.Contains(args[1].Trim());
            }

            return false;
        }

        return false;
    }

    public static IReadOnlyList<SessionScopeOptionDto> BuildApplyEditsScopeOptions(
        string workspaceAlias,
        PreparedEditPlan plan)
    {
        if (plan.Files.Any(f => string.Equals(f.Op, "delete", StringComparison.OrdinalIgnoreCase)))
        {
            return [];
        }

        var options = new List<SessionScopeOptionDto>();
        var commonDir = FindCommonDirectoryPrefix(plan.Files.Select(f => f.RelativePath).ToList());
        if (!string.IsNullOrWhiteSpace(commonDir))
        {
            options.Add(new SessionScopeOptionDto(
                Scope: $"dir:{commonDir}/*",
                Label: $"Allow edits under {commonDir}/* in {workspaceAlias}"));
        }

        options.Add(new SessionScopeOptionDto(
            Scope: "workspace:*",
            Label: $"Allow all non-delete edits in {workspaceAlias} for this session"));

        return options;
    }

    public static IReadOnlyList<SessionScopeOptionDto> BuildRunChecksScopeOptions(
        string workspaceAlias,
        string? preset,
        string? executable,
        IReadOnlyList<string>? arguments)
    {
        if (string.Equals(preset?.Trim(), "verify_gate", StringComparison.Ordinal))
        {
            return
            [
                new SessionScopeOptionDto(
                    Scope: "cmd:verify_gate",
                    Label: $"Allow preset verify_gate in {workspaceAlias} for this session")
            ];
        }

        var exe = (executable ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(exe))
        {
            return [];
        }

        var args = arguments ?? [];
        string scope;
        if (exe == "npm" && args.Count >= 2 && string.Equals(args[0], "run", StringComparison.OrdinalIgnoreCase))
        {
            scope = $"cmd:npm run {args[1].Trim()}";
        }
        else if (args.Count >= 1 && !args[0].StartsWith('-'))
        {
            scope = $"cmd:{exe} {args[0].Trim()}";
        }
        else
        {
            scope = $"cmd:{exe}";
        }

        var display = scope["cmd:".Length..];
        return
        [
            new SessionScopeOptionDto(
                Scope: scope,
                Label: $"Allow '{display}' in {workspaceAlias} for this session")
        ];
    }

    private static string? FindCommonDirectoryPrefix(IReadOnlyList<string> relativePaths)
    {
        if (relativePaths.Count == 0) return null;

        var dirPartsList = new List<string[]>(relativePaths.Count);
        foreach (var raw in relativePaths)
        {
            var norm = raw.Replace('\\', '/').TrimStart('/');
            var lastSlash = norm.LastIndexOf('/');
            if (lastSlash <= 0)
            {
                // Root-level file means there is no shared subdirectory prefix
                return null;
            }

            dirPartsList.Add(norm[..lastSlash].Split('/', StringSplitOptions.RemoveEmptyEntries));
        }

        var comparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

        var common = dirPartsList[0];
        var commonLen = common.Length;

        for (var i = 1; i < dirPartsList.Count; i++)
        {
            var parts = dirPartsList[i];
            var maxLen = Math.Min(commonLen, parts.Length);
            var matched = 0;
            while (matched < maxLen && comparer.Equals(common[matched], parts[matched]))
            {
                matched++;
            }

            commonLen = matched;
            if (commonLen == 0)
            {
                return null;
            }
        }

        return string.Join('/', common.Take(commonLen));
    }
}
