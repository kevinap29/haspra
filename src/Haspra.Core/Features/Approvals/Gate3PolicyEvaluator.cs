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
                return !HasCustomMsBuildOverrides(args);
            }

            if (sub == "format")
            {
                for (var i = 1; i < args.Count; i++)
                {
                    if (args[i] == "--")
                    {
                        break;
                    }

                    if (string.Equals(args[i], "--verify-no-changes", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                return false;
            }

            return false;
        }

        if (exe == "npm")
        {
            if (args.Count == 0) return false;
            if (HasUnsafeNpmFlags(args)) return false;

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
            var scriptName = args[1].Trim();
            if (string.IsNullOrWhiteSpace(scriptName) || scriptName.StartsWith('-'))
            {
                return [];
            }

            scope = $"cmd:npm run {scriptName}";
        }
        else if (args.Count >= 1 && !args[0].StartsWith('-'))
        {
            scope = $"cmd:{exe} {args[0].Trim()}";
        }
        else
        {
            // Never allow bare 'cmd:<exe>' scope without a non-flag subcommand/script (Approve Once only)
            return [];
        }

        var display = scope["cmd:".Length..];
        return
        [
            new SessionScopeOptionDto(
                Scope: scope,
                Label: $"Allow '{display}' in {workspaceAlias} for this session")
        ];
    }

    private static bool HasCustomMsBuildOverrides(IReadOnlyList<string> args)
    {
        for (var i = 1; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg == "--")
            {
                break;
            }

            if (arg.Equals("-p", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("/p", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("-p:", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("/p:", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--property", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("/property", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--property:", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("/property:", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("-t", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("/t", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("-t:", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("/t:", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--target", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("/target", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--target:", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("/target:", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasUnsafeNpmFlags(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg == "--")
            {
                break;
            }

            if (arg.Equals("--prefix", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--prefix=", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("-C", StringComparison.Ordinal) ||
                (arg.StartsWith("-C", StringComparison.Ordinal) && arg.Length > 2 && !arg.StartsWith("--", StringComparison.Ordinal)) ||
                arg.Equals("--workspace", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--workspace=", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("-w", StringComparison.Ordinal) ||
                (arg.StartsWith("-w", StringComparison.Ordinal) && arg.Length > 2 && !arg.StartsWith("--", StringComparison.Ordinal)) ||
                arg.Equals("--script-shell", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--script-shell=", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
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
