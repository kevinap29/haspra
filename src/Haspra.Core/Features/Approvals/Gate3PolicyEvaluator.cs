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

    private static readonly HashSet<string> HighRiskBuildExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".csproj",
        ".fsproj",
        ".vbproj",
        ".props",
        ".targets"
    };

    private static readonly HashSet<string> HighRiskManifestFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "package.json",
        "nuget.config",
        "global.json",
        "dotnet-tools.json",
        ".antigravity-sdlc.json"
    };

    public static bool IsHighRiskBuildOrManifestFile(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        var normalized = relativePath.Replace('\\', '/').Trim().TrimEnd('/');
        if (normalized.Length == 0)
        {
            return false;
        }

        var lastSlash = normalized.LastIndexOf('/');
        var fileName = lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized;
        if (fileName.Length == 0)
        {
            return false;
        }

        if (HighRiskManifestFileNames.Contains(fileName))
        {
            return true;
        }

        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && HighRiskBuildExtensions.Contains(ext);
    }

    public static bool ContainsHighRiskBuildOrManifestFile(IReadOnlyList<string>? relativePaths) =>
        relativePaths is not null && relativePaths.Any(IsHighRiskBuildOrManifestFile);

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
            if (sub == "build")
            {
                return !HasCustomMsBuildOverrides(args);
            }

            if (sub == "test")
            {
                for (var i = 1; i < args.Count; i++)
                {
                    if (args[i] == "--")
                    {
                        return false;
                    }
                }

                return !HasCustomMsBuildOverrides(args);
            }

            if (sub == "format")
            {
                if (HasCustomMsBuildOverrides(args))
                {
                    return false;
                }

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

            if (sub is "run" or "run-script" && args.Count >= 2)
            {
                return SafeNpmRunScripts.Contains(args[1].Trim());
            }

            return false;
        }

        return false;
    }

    public static IReadOnlyList<SessionScopeOptionDto> BuildApplyEditsScopeOptions(
        string workspaceAlias,
        PreparedEditPlan plan,
        string? workspaceAutoApproveOverride = null)
    {
        if (string.Equals(workspaceAutoApproveOverride?.Trim(), "AlwaysAsk", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        if (plan.Files.Any(f => string.Equals(f.Op, "delete", StringComparison.OrdinalIgnoreCase)) ||
            plan.Files.Any(f => IsHighRiskBuildOrManifestFile(f.RelativePath)) ||
            plan.ApprovalPayload.HasAntiSlopDefects)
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
        IReadOnlyList<string>? arguments,
        string? workspaceAutoApproveOverride = null)
    {
        if (string.Equals(workspaceAutoApproveOverride?.Trim(), "AlwaysAsk", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        if (!IsSafeRunChecksCommand(preset, executable, arguments))
        {
            return [];
        }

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
        var firstArg = args.Count >= 1 ? args[0].Trim() : string.Empty;
        if (exe == "npm" &&
            args.Count >= 1 &&
            (string.Equals(firstArg, "run", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(firstArg, "run-script", StringComparison.OrdinalIgnoreCase)))
        {
            if (args.Count < 2)
            {
                return [];
            }

            var scriptName = args[1].Trim();
            if (string.IsNullOrWhiteSpace(scriptName) || scriptName.StartsWith('-'))
            {
                return [];
            }

            scope = $"cmd:npm {firstArg.ToLowerInvariant()} {scriptName}";
        }
        else if (args.Count >= 1 && !string.IsNullOrWhiteSpace(firstArg) && !firstArg.StartsWith('-'))
        {
            scope = $"cmd:{exe} {firstArg}";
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
            if (MatchesMsBuildOverrideSwitch(args[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesMsBuildOverrideSwitch(string arg)
    {
        if (string.IsNullOrEmpty(arg))
        {
            return false;
        }

        // MSBuild response files (@file.rsp) can smuggle arbitrary -p:/-bl:/-t: overrides
        if (arg[0] == '@')
        {
            return true;
        }

        if (arg.Length < 2)
        {
            return false;
        }

        // System.CommandLine parses attached single-dash -l<logger> (e.g. -lMyLogger,a.dll) as --logger
        if (arg.Length > 2 && arg[0] == '-' && arg[1] != '-' && arg[1] is 'l' or 'L')
        {
            return true;
        }

        ReadOnlySpan<char> body;
        if (arg.StartsWith("--", StringComparison.Ordinal))
        {
            body = arg.AsSpan(2);
        }
        else if (arg[0] is '-' or '/')
        {
            body = arg.AsSpan(1);
        }
        else
        {
            return false;
        }

        var colonIdx = body.IndexOf(':');
        var eqIdx = body.IndexOf('=');
        var sepIdx = colonIdx >= 0 && eqIdx >= 0 ? Math.Min(colonIdx, eqIdx) : Math.Max(colonIdx, eqIdx);
        var name = sepIdx >= 0 ? body[..sepIdx] : body;

        return name.Equals("p", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("property", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("rp", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("restoreProperty", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("t", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("target", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("ts", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("targets", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("bl", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("binaryLogger", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("binarylog", StringComparison.OrdinalIgnoreCase) ||
               MatchesNumberedSwitchName(name, "fl") ||
               MatchesNumberedSwitchName(name, "flp") ||
               MatchesNumberedSwitchName(name, "fileLogger") ||
               MatchesNumberedSwitchName(name, "fileLoggerParameters") ||
               name.Equals("l", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("logger", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("dl", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("distributedLogger", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("dfl", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("distributedFileLogger", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("pp", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("preprocess", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("profileEvaluation", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("irc", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("inputResultsCaches", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("orc", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("outputResultsCache", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("report", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("getResultOutputFile", StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesNumberedSwitchName(ReadOnlySpan<char> name, string prefix)
    {
        if (name.Equals(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (name.Length <= prefix.Length ||
            !name[..prefix.Length].Equals(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var ch in name[prefix.Length..])
        {
            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }

        return true;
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

            if (string.IsNullOrEmpty(arg) || !arg.StartsWith('-') || arg == "-")
            {
                continue;
            }

            var eqIdx = arg.IndexOf('=');
            var flagPart = eqIdx >= 0 ? arg[..eqIdx] : arg;
            var isDoubleDash = flagPart.StartsWith("--", StringComparison.Ordinal);
            var name = isDoubleDash ? flagPart[2..] : flagPart[1..];
            if (name.Length == 0)
            {
                continue;
            }

            if (IsNoptLongOptionMatch(name, "node-options", minPrefixLen: 3) ||
                IsNoptLongOptionMatch(name, "script-shell", minPrefixLen: 3) ||
                IsNoptLongOptionMatch(name, "prefix", minPrefixLen: 5) ||
                IsNoptLongOptionMatch(name, "userconfig", minPrefixLen: 5) ||
                IsNoptLongOptionMatch(name, "globalconfig", minPrefixLen: 7) ||
                IsNoptLongOptionMatch(name, "workspace", minPrefixLen: 4) ||
                IsNoptLongOptionMatch(name, "workspaces", minPrefixLen: 4) ||
                name.Equals("ws", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!isDoubleDash && (name.Contains('C', StringComparison.Ordinal) || name.Contains('w', StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNoptLongOptionMatch(string name, string fullOption, int minPrefixLen) =>
        name.Length >= minPrefixLen &&
        name.Length <= fullOption.Length &&
        fullOption.StartsWith(name, StringComparison.OrdinalIgnoreCase);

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
