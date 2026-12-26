using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Haspra.Security;

public sealed record RepoSdlcConfig(
    bool AllowEfMigrations = false,
    bool AllowAllDirectDbCli = false,
    IReadOnlyList<string>? AllowedDirectDbClis = null,
    string DropdownPolicy = "strict");

public sealed class BuiltInGuardrailOptions
{
    public string? Cwd { get; init; }
    public Func<IReadOnlyList<string>, string?, IReadOnlyDictionary<string, string>, string?>? BranchResolver { get; init; }
    public IReadOnlyDictionary<string, string>? EnvOverrides { get; init; }
    public bool AllowGitCommit { get; init; }
    public RepoSdlcConfig? RepoConfig { get; init; }
    public int Depth { get; init; }
}

public sealed record BuiltInGuardrailHookDecision(
    [property: JsonPropertyName("decision")] string Decision,
    [property: JsonPropertyName("reason")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Reason = null);

/// <summary>
/// Deterministic native C# port of the Antigravity SDLC command guardrail engine
/// (DB-First policy, Git branch &amp; destructive command safety, recursive wipe protection,
/// shell wrapper / command-substitution recursion, and per-repo opt-outs).
/// Runs with zero Node.js dependency.
/// </summary>
public static partial class BuiltInSdlcGuardrailEvaluator
{
    private const int MaxNestingDepth = 3;
    private const int MaxConfigWalkDepth = 12;

    private static readonly RepoSdlcConfig DefaultRepoConfig = new();
    private static readonly RepoSdlcConfig CodeFirstPreset = new(AllowEfMigrations: true, AllowAllDirectDbCli: false, DropdownPolicy: "strict");
    private static readonly RepoSdlcConfig ThirdPartyRelaxedPreset = new(AllowEfMigrations: true, AllowAllDirectDbCli: false, DropdownPolicy: "relaxed");

    private static readonly HashSet<string> ValidDropdownPolicies = new(StringComparer.Ordinal)
    {
        "strict", "relaxed", "off"
    };

    private static readonly HashSet<string> CommandWrappers = new(StringComparer.OrdinalIgnoreCase)
    {
        "sudo", "env", "command", "nohup", "time", "rtk"
    };

    private static readonly HashSet<string> ShellExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "sh", "bash", "zsh", "dash", "pwsh", "powershell", "cmd"
    };

    private static readonly HashSet<string> DirChangeCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "cd", "set-location", "sl", "pushd"
    };

    private static readonly HashSet<string> DirectDbClis = new(StringComparer.OrdinalIgnoreCase)
    {
        "sqlcmd", "invoke-sqlcmd", "sqlite3", "psql", "mysql", "sqlpackage"
    };

    private static readonly HashSet<string> DotnetEfValueFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "-p", "--project", "-s", "--startup-project", "-c", "--context",
        "--configuration", "-f", "--framework", "-r", "--runtime",
        "--msbuildprojectextensionspath"
    };

    private static readonly HashSet<string> ProtectedBranches = new(StringComparer.OrdinalIgnoreCase)
    {
        "main", "master", "develop"
    };

    private static readonly HashSet<string> GitGlobalValueFlags = new(StringComparer.Ordinal)
    {
        "-C", "-c", "--git-dir", "--work-tree", "--namespace",
        "--exec-path", "--super-prefix", "--config-env"
    };

    private static readonly HashSet<string> GitPushValueFlags = new(StringComparer.Ordinal)
    {
        "--repo", "--receive-pack", "--exec", "-o", "--push-option"
    };

    private static readonly HashSet<string> GitCheckoutValueFlags = new(StringComparer.Ordinal)
    {
        "-b", "-B", "--orphan", "--conflict", "-U", "--unified", "--pathspec-from-file"
    };

    private static readonly HashSet<string> GitRestoreValueFlags = new(StringComparer.Ordinal)
    {
        "-s", "--source", "--conflict", "--pathspec-from-file"
    };

    private static readonly HashSet<string> GitBranchValueFlags = new(StringComparer.Ordinal)
    {
        "--contains", "--no-contains", "--merged", "--no-merged",
        "--points-at", "--sort", "--format", "-u", "--set-upstream-to"
    };

    private static readonly HashSet<string> PsDeleteCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "remove-item", "ri", "del", "erase", "rd", "rmdir"
    };

    private static readonly HashSet<string> PsDeleteIgnoredValueFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "-exclude", "-include", "-filter", "-stream", "-credential",
        "-erroraction", "-ea", "-warningaction", "-wa",
        "-informationaction", "-infa", "-outvariable", "-ov",
        "-errorvariable", "-ev"
    };

    private static readonly HashSet<string> DangerousWipeExactPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        ".", "..", "./", ".\\", "../", "..\\",
        "/", "\\", "~", "~/", "~\\",
        "*", "/*", "\\*", "./*", ".\\*", "../*", "..\\*", "~/*", "~\\*",
        "$home", "${home}", "$env:userprofile"
    };

    private readonly record struct ShellToken(string Text, bool Quoted);

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*=", RegexOptions.Compiled, matchTimeoutMilliseconds: 250)]
    private static partial Regex EnvAssignmentRegex();

    [GeneratedRegex(@"^-[a-zA-Z]+$", RegexOptions.Compiled, matchTimeoutMilliseconds: 250)]
    private static partial Regex ShortFlagBundleRegex();

    [GeneratedRegex(@"^[/\\]+$", RegexOptions.Compiled, matchTimeoutMilliseconds: 250)]
    private static partial Regex SlashesOnlyRegex();

    [GeneratedRegex(@"^[a-zA-Z]:[/\\]*\*?$", RegexOptions.Compiled, matchTimeoutMilliseconds: 250)]
    private static partial Regex WindowsDriveRootRegex();

    [GeneratedRegex(@"^[A-Za-z0-9+/]+={0,2}$", RegexOptions.Compiled, matchTimeoutMilliseconds: 250)]
    private static partial Regex Base64PayloadRegex();

    [GeneratedRegex(@"^[a-z0-9_-]+$", RegexOptions.Compiled, matchTimeoutMilliseconds: 250)]
    private static partial Regex LowerDbCliTokenRegex();

    [GeneratedRegex(@"```[\s\S]*?```|~~~[\s\S]*?~~~", RegexOptions.Compiled, matchTimeoutMilliseconds: 250)]
    private static partial Regex MarkdownFencedBlockRegex();

    [GeneratedRegex(@"<!--\s*antigravity-sdlc:\s*([\s\S]*?)-->", RegexOptions.Compiled | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex AgentsOptOutCommentRegex();

    public static bool IsFailClosedEnabled() =>
        !string.Equals(Environment.GetEnvironmentVariable("SDLC_GUARDRAIL_FAIL_CLOSED"), "0", StringComparison.Ordinal);

    public static BuiltInGuardrailHookDecision HandleStdinPayload(
        string? raw,
        bool? failClosedOverride = null,
        BuiltInGuardrailOptions? evalOptions = null)
    {
        var failClosed = failClosedOverride ?? IsFailClosedEnabled();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return failClosed
                ? new BuiltInGuardrailHookDecision(
                    "deny",
                    "[SDLC Guardrail] Empty or unreadable hook stdin payload blocked (fail-closed; set SDLC_GUARDRAIL_FAIL_CLOSED=0 to allow).")
                : new BuiltInGuardrailHookDecision("allow");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(raw);
        }
        catch (JsonException)
        {
            return failClosed
                ? new BuiltInGuardrailHookDecision(
                    "deny",
                    "[SDLC Guardrail] Malformed JSON hook payload blocked (fail-closed; set SDLC_GUARDRAIL_FAIL_CLOSED=0 to allow).")
                : new BuiltInGuardrailHookDecision("allow");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return failClosed
                    ? new BuiltInGuardrailHookDecision(
                        "deny",
                        "[SDLC Guardrail] Invalid hook payload object blocked (fail-closed; set SDLC_GUARDRAIL_FAIL_CLOSED=0 to allow).")
                    : new BuiltInGuardrailHookDecision("allow");
            }

            var commandLine = ExtractCommand(doc.RootElement);
            if (string.IsNullOrWhiteSpace(commandLine))
            {
                return new BuiltInGuardrailHookDecision("allow");
            }

            var cwd = ExtractCwd(doc.RootElement);
            var effectiveOptions = new BuiltInGuardrailOptions
            {
                Cwd = cwd ?? evalOptions?.Cwd,
                BranchResolver = evalOptions?.BranchResolver,
                EnvOverrides = evalOptions?.EnvOverrides,
                AllowGitCommit = evalOptions?.AllowGitCommit ?? false,
                RepoConfig = evalOptions?.RepoConfig,
                Depth = evalOptions?.Depth ?? 0
            };

            var denyReason = EvaluateCommandLine(commandLine, effectiveOptions);
            return denyReason is not null
                ? new BuiltInGuardrailHookDecision("deny", denyReason)
                : new BuiltInGuardrailHookDecision("allow");
        }
    }

    public static string? EvaluateCommandLine(string commandLine, BuiltInGuardrailOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        var depth = options?.Depth ?? 0;
        if (depth > MaxNestingDepth)
        {
            return "[SDLC Guardrail] Command nesting depth exceeded (> 3); blocked to prevent guardrail bypass.";
        }

        var currentCwd = string.IsNullOrWhiteSpace(options?.Cwd)
            ? Directory.GetCurrentDirectory()
            : options!.Cwd!;
        var branchResolver = options?.BranchResolver ?? ResolveCurrentGitBranch;
        var allowGitCommit = options?.AllowGitCommit ?? false;

        var segments = SplitSegments(commandLine);
        foreach (var segment in segments)
        {
            var rawTokens = TokenizeSegment(segment);
            var (tokens, segEnv) = StripLeadingPrefixes(rawTokens);

            Dictionary<string, string> envOverrides;
            if (options?.EnvOverrides is not null && options.EnvOverrides.Count > 0)
            {
                envOverrides = new Dictionary<string, string>(options.EnvOverrides, StringComparer.Ordinal);
                foreach (var kvp in segEnv)
                {
                    envOverrides[kvp.Key] = kvp.Value;
                }
            }
            else
            {
                envOverrides = segEnv;
            }

            var substitutions = ExtractCommandSubstitutions(segment);
            foreach (var subCmd in substitutions)
            {
                var subReason = EvaluateCommandLine(subCmd, new BuiltInGuardrailOptions
                {
                    Cwd = currentCwd,
                    BranchResolver = branchResolver,
                    EnvOverrides = envOverrides,
                    AllowGitCommit = allowGitCommit,
                    RepoConfig = options?.RepoConfig,
                    Depth = depth + 1
                });
                if (subReason is not null)
                {
                    return subReason;
                }
            }

            if (tokens.Count == 0)
            {
                continue;
            }

            var exe = NormalizeExeName(tokens[0].Text);

            if (DirChangeCommands.Contains(exe))
            {
                var targetDir = ExtractDirectoryChangeTarget(tokens);
                if (!string.IsNullOrEmpty(targetDir) && !string.Equals(targetDir, "-", StringComparison.Ordinal))
                {
                    try
                    {
                        currentCwd = Path.GetFullPath(Path.Combine(currentCwd, targetDir));
                    }
                    catch
                    {
                        // Ignore invalid path in cd; subsequent checks remain conservative.
                    }
                }
                continue;
            }

            var effectiveConfig = options?.RepoConfig ?? ResolveRepoSdlcConfig(currentCwd);

            var dbCliReason = CheckDirectDbCli(exe, effectiveConfig);
            if (dbCliReason is not null)
            {
                return dbCliReason;
            }

            if (string.Equals(exe, "git", StringComparison.Ordinal))
            {
                var gitReason = CheckGitCommand(tokens, currentCwd, branchResolver, envOverrides, allowGitCommit);
                if (gitReason is not null)
                {
                    return gitReason;
                }
            }

            if (string.Equals(exe, "dotnet", StringComparison.Ordinal))
            {
                var efReason = CheckDotnetEf(tokens, effectiveConfig);
                if (efReason is not null)
                {
                    return efReason;
                }
            }

            if (string.Equals(exe, "rm", StringComparison.Ordinal))
            {
                var rmReason = CheckRmCommand(tokens) ?? CheckPowerShellDeleteCommand(tokens);
                if (rmReason is not null)
                {
                    return rmReason;
                }
            }

            if (PsDeleteCommands.Contains(exe))
            {
                var psDelReason = CheckPowerShellDeleteCommand(tokens);
                if (psDelReason is not null)
                {
                    return psDelReason;
                }
            }

            if (ShellExecutables.Contains(exe))
            {
                var isPowerShell = string.Equals(exe, "pwsh", StringComparison.Ordinal) ||
                                   string.Equals(exe, "powershell", StringComparison.Ordinal);

                for (var i = 1; i < tokens.Count; i++)
                {
                    var flag = tokens[i].Text.ToLowerInvariant();
                    if (isPowerShell && IsPowerShellEncodedFlag(flag))
                    {
                        if (i + 1 >= tokens.Count)
                        {
                            return "[SDLC Guardrail] Unreadable PowerShell -EncodedCommand payload is blocked.";
                        }

                        var decoded = DecodePowerShellEncodedCommand(tokens[i + 1].Text);
                        if (decoded is null)
                        {
                            return "[SDLC Guardrail] Unreadable PowerShell -EncodedCommand payload is blocked.";
                        }

                        var nestedReason = EvaluateCommandLine(decoded, new BuiltInGuardrailOptions
                        {
                            Cwd = currentCwd,
                            BranchResolver = branchResolver,
                            EnvOverrides = envOverrides,
                            AllowGitCommit = allowGitCommit,
                            RepoConfig = options?.RepoConfig,
                            Depth = depth + 1
                        });
                        if (nestedReason is not null)
                        {
                            return nestedReason;
                        }

                        i++;
                        continue;
                    }

                    if ((flag is "-c" or "-command" or "/c") && i + 1 < tokens.Count)
                    {
                        var nestedReason = EvaluateCommandLine(tokens[i + 1].Text, new BuiltInGuardrailOptions
                        {
                            Cwd = currentCwd,
                            BranchResolver = branchResolver,
                            EnvOverrides = envOverrides,
                            AllowGitCommit = allowGitCommit,
                            RepoConfig = options?.RepoConfig,
                            Depth = depth + 1
                        });
                        if (nestedReason is not null)
                        {
                            return nestedReason;
                        }

                        i++;
                    }
                }
            }
        }

        return null;
    }

    public static RepoSdlcConfig ResolveRepoSdlcConfig(string? startCwd)
    {
        if (string.IsNullOrWhiteSpace(startCwd))
        {
            return DefaultRepoConfig;
        }

        string currentDir;
        try
        {
            currentDir = Path.GetFullPath(startCwd);
        }
        catch
        {
            return DefaultRepoConfig;
        }

        var walkDirs = new List<string>(MaxConfigWalkDepth);
        for (var level = 0; level < MaxConfigWalkDepth; level++)
        {
            walkDirs.Add(currentDir);
            try
            {
                if (Directory.Exists(Path.Combine(currentDir, ".git")) ||
                    File.Exists(Path.Combine(currentDir, ".git")))
                {
                    break;
                }
            }
            catch
            {
                break;
            }

            var parent = Path.GetDirectoryName(currentDir);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, currentDir, StringComparison.Ordinal))
            {
                break;
            }

            currentDir = parent;
        }

        foreach (var candidateDir in walkDirs)
        {
            var jsonPath = Path.Combine(candidateDir, ".antigravity-sdlc.json");
            if (!File.Exists(jsonPath))
            {
                continue;
            }

            try
            {
                var raw = File.ReadAllText(jsonPath, Encoding.UTF8);
                using var doc = JsonDocument.Parse(raw);
                return ParseRepoSdlcJson(doc.RootElement);
            }
            catch
            {
                return DefaultRepoConfig;
            }
        }

        foreach (var candidateDir in walkDirs)
        {
            var agentsPath = Path.Combine(candidateDir, "AGENTS.md");
            if (!File.Exists(agentsPath))
            {
                continue;
            }

            try
            {
                var md = File.ReadAllText(agentsPath, Encoding.UTF8);
                var markerConfig = ParseAgentsMdOptOut(md);
                if (markerConfig is not null)
                {
                    return markerConfig;
                }
            }
            catch
            {
                return DefaultRepoConfig;
            }
        }

        return DefaultRepoConfig;
    }

    public static RepoSdlcConfig? ParseAgentsMdOptOut(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            return null;
        }

        // Ignore example markers inside fenced code blocks so documentation examples never activate opt-outs.
        var stripped = MarkdownFencedBlockRegex().Replace(markdown, string.Empty);
        var match = AgentsOptOutCommentRegex().Match(stripped);
        if (!match.Success)
        {
            return null;
        }

        var config = DefaultRepoConfig;
        var tokens = match.Groups[1].Value
            .Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var token in tokens)
        {
            var eqIdx = token.IndexOf('=');
            if (eqIdx <= 0)
            {
                continue;
            }

            var key = token[..eqIdx].Trim();
            var val = token[(eqIdx + 1)..].Trim();

            if (string.Equals(key, "preset", StringComparison.Ordinal))
            {
                config = ApplyPreset(val, config);
            }
            else if (string.Equals(key, "allowEfMigrations", StringComparison.Ordinal))
            {
                if (string.Equals(val, "true", StringComparison.Ordinal))
                    config = config with { AllowEfMigrations = true };
                else if (string.Equals(val, "false", StringComparison.Ordinal))
                    config = config with { AllowEfMigrations = false };
            }
            else if (string.Equals(key, "allowDirectDbCli", StringComparison.Ordinal))
            {
                if (string.Equals(val, "true", StringComparison.Ordinal))
                {
                    config = config with { AllowAllDirectDbCli = true, AllowedDirectDbClis = null };
                }
                else if (string.Equals(val, "false", StringComparison.Ordinal))
                {
                    config = config with { AllowAllDirectDbCli = false, AllowedDirectDbClis = null };
                }
                else
                {
                    var parts = val.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (parts.Length > 0 && parts.All(p => LowerDbCliTokenRegex().IsMatch(p)))
                    {
                        config = config with { AllowAllDirectDbCli = false, AllowedDirectDbClis = parts };
                    }
                }
            }
            else if (string.Equals(key, "dropdownPolicy", StringComparison.Ordinal) &&
                     ValidDropdownPolicies.Contains(val))
            {
                config = config with { DropdownPolicy = val };
            }
        }

        return config;
    }

    private static RepoSdlcConfig ParseRepoSdlcJson(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return DefaultRepoConfig;
        }

        var config = DefaultRepoConfig;
        if (root.TryGetProperty("preset", out var presetEl) && presetEl.ValueKind == JsonValueKind.String)
        {
            config = ApplyPreset(presetEl.GetString(), config);
        }

        if (root.TryGetProperty("allowEfMigrations", out var efEl) &&
            efEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            config = config with { AllowEfMigrations = efEl.GetBoolean() };
        }

        if (root.TryGetProperty("allowDirectDbCli", out var dbEl))
        {
            if (dbEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                config = config with { AllowAllDirectDbCli = dbEl.GetBoolean(), AllowedDirectDbClis = null };
            }
            else if (dbEl.ValueKind == JsonValueKind.Array)
            {
                var list = new List<string>();
                var allValid = true;
                foreach (var item in dbEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                    {
                        allValid = false;
                        break;
                    }

                    var s = item.GetString();
                    if (string.IsNullOrWhiteSpace(s) || !string.Equals(s, s.ToLowerInvariant(), StringComparison.Ordinal))
                    {
                        allValid = false;
                        break;
                    }

                    list.Add(s);
                }

                if (allValid)
                {
                    config = config with { AllowAllDirectDbCli = false, AllowedDirectDbClis = list };
                }
            }
        }

        if (root.TryGetProperty("dropdownPolicy", out var ddEl) &&
            ddEl.ValueKind == JsonValueKind.String &&
            ddEl.GetString() is string ddVal &&
            ValidDropdownPolicies.Contains(ddVal))
        {
            config = config with { DropdownPolicy = ddVal };
        }

        return config;
    }

    private static RepoSdlcConfig ApplyPreset(string? preset, RepoSdlcConfig fallback) => preset switch
    {
        "db-first-strict" => DefaultRepoConfig,
        "code-first" => CodeFirstPreset,
        "third-party-relaxed" => ThirdPartyRelaxedPreset,
        _ => fallback
    };

    private static string? CheckDirectDbCli(string exe, RepoSdlcConfig repoConfig)
    {
        if (!DirectDbClis.Contains(exe))
        {
            return null;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("SDLC_ALLOW_DB_CLI"), "1", StringComparison.Ordinal) ||
            repoConfig.AllowAllDirectDbCli ||
            (repoConfig.AllowedDirectDbClis is not null &&
             repoConfig.AllowedDirectDbClis.Contains(exe.ToLowerInvariant(), StringComparer.Ordinal)))
        {
            return null;
        }

        return $"[SDLC Guardrail] Direct database CLI execution ('{exe}') is blocked by DB-first policy.";
    }

    private static string? CheckDotnetEf(List<ShellToken> tokens, RepoSdlcConfig repoConfig)
    {
        if (tokens.Count < 3 || !string.Equals(tokens[1].Text, "ef", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var subcommands = new List<string>();
        for (var i = 2; i < tokens.Count; i++)
        {
            var t = tokens[i].Text;
            if (DotnetEfValueFlags.Contains(t))
            {
                i++;
                continue;
            }

            if (t.StartsWith('-'))
            {
                continue;
            }

            subcommands.Add(t.ToLowerInvariant());
        }

        var efAllowed = string.Equals(Environment.GetEnvironmentVariable("SDLC_ALLOW_EF_MIGRATIONS"), "1", StringComparison.Ordinal) ||
                        repoConfig.AllowEfMigrations;

        if (subcommands.Count >= 1 && string.Equals(subcommands[0], "migrations", StringComparison.Ordinal))
        {
            return efAllowed
                ? null
                : "[SDLC Guardrail] EF Core Code-First command 'dotnet ef migrations' is blocked by DB-first policy.";
        }

        if (subcommands.Count >= 2 &&
            string.Equals(subcommands[0], "database", StringComparison.Ordinal) &&
            string.Equals(subcommands[1], "update", StringComparison.Ordinal))
        {
            return efAllowed
                ? null
                : "[SDLC Guardrail] EF Core Code-First command 'dotnet ef database update' is blocked by DB-first policy.";
        }

        return null;
    }

    private static string? CheckGitCommand(
        List<ShellToken> tokens,
        string cwd,
        Func<IReadOnlyList<string>, string?, IReadOnlyDictionary<string, string>, string?> branchResolver,
        IReadOnlyDictionary<string, string> envOverrides,
        bool allowGitCommit)
    {
        var i = 1;
        var globalGitArgs = new List<string>();
        while (i < tokens.Count)
        {
            var t = tokens[i].Text;
            if (string.Equals(t, "--", StringComparison.Ordinal))
            {
                i++;
                break;
            }

            if (GitGlobalValueFlags.Contains(t))
            {
                if (i + 1 < tokens.Count && t is "-C" or "--git-dir" or "--work-tree")
                {
                    globalGitArgs.Add(t);
                    globalGitArgs.Add(tokens[i + 1].Text);
                }

                i += 2;
                continue;
            }

            if (t.StartsWith("--git-dir=", StringComparison.Ordinal) ||
                t.StartsWith("--work-tree=", StringComparison.Ordinal) ||
                (t.StartsWith("-C", StringComparison.Ordinal) && t.Length > 2))
            {
                globalGitArgs.Add(t);
                i++;
                continue;
            }

            if (t.StartsWith('-'))
            {
                i++;
                continue;
            }

            break;
        }

        if (i >= tokens.Count)
        {
            return null;
        }

        var subcmd = tokens[i].Text.ToLowerInvariant();

        if (subcmd == "commit")
        {
            var commitAllowed = allowGitCommit ||
                                string.Equals(Environment.GetEnvironmentVariable("SDLC_ALLOW_GIT_COMMIT"), "1", StringComparison.Ordinal);
            return commitAllowed
                ? null
                : "[SDLC Guardrail] Autonomous 'git commit' is blocked. Require explicit user confirmation (or set SDLC_ALLOW_GIT_COMMIT=1 for intentional manual override).";
        }

        if (subcmd == "reset")
        {
            for (var j = i + 1; j < tokens.Count; j++)
            {
                if (string.Equals(tokens[j].Text, "--hard", StringComparison.Ordinal))
                {
                    return "[SDLC Guardrail] Destructive 'git reset --hard' is blocked. Require explicit user confirmation outside automated agent runs.";
                }
            }

            return null;
        }

        if (subcmd == "clean")
        {
            var hasDryRun = false;
            var hasForce = false;
            var hasDir = false;
            var hasIgnored = false;
            for (var j = i + 1; j < tokens.Count; j++)
            {
                var arg = tokens[j].Text;
                if (string.Equals(arg, "--", StringComparison.Ordinal)) break;
                if (arg is "-e" or "--exclude")
                {
                    j++;
                    continue;
                }

                if (arg.StartsWith("-e", StringComparison.Ordinal) && arg.Length > 2) continue;
                if (string.Equals(arg, "--dry-run", StringComparison.Ordinal)) hasDryRun = true;
                if (string.Equals(arg, "--force", StringComparison.Ordinal)) hasForce = true;
                if (ShortFlagBundleRegex().IsMatch(arg))
                {
                    if (arg.Contains('n')) hasDryRun = true;
                    if (arg.Contains('f')) hasForce = true;
                    if (arg.Contains('d')) hasDir = true;
                    if (arg.Contains('x') || arg.Contains('X')) hasIgnored = true;
                }
            }

            if (hasDryRun) return null;
            if (hasForce && (hasDir || hasIgnored))
            {
                return "[SDLC Guardrail] Destructive 'git clean' (-fd/-fx/-fX/-fdx) is blocked. Require explicit user confirmation.";
            }

            return null;
        }

        if (subcmd == "checkout")
        {
            var afterDoubleDash = false;
            for (var j = i + 1; j < tokens.Count; j++)
            {
                var arg = tokens[j].Text;
                if (!afterDoubleDash && string.Equals(arg, "--", StringComparison.Ordinal))
                {
                    afterDoubleDash = true;
                    continue;
                }

                if (!afterDoubleDash && GitCheckoutValueFlags.Contains(arg))
                {
                    j++;
                    continue;
                }

                if (!afterDoubleDash && arg.StartsWith('-')) continue;
                if (IsDotWorktreeTarget(arg))
                {
                    return "[SDLC Guardrail] Destructive 'git checkout .' / 'git checkout -- .' discards all unstaged worktree changes and is blocked. Require explicit user confirmation.";
                }
            }

            return null;
        }

        if (subcmd == "restore")
        {
            var hasStaged = false;
            var hasWorktree = false;
            var afterDoubleDash = false;
            var targets = new List<string>();

            for (var j = i + 1; j < tokens.Count; j++)
            {
                var arg = tokens[j].Text;
                if (!afterDoubleDash && string.Equals(arg, "--", StringComparison.Ordinal))
                {
                    afterDoubleDash = true;
                    continue;
                }

                if (!afterDoubleDash && GitRestoreValueFlags.Contains(arg))
                {
                    j++;
                    continue;
                }

                if (!afterDoubleDash && arg.StartsWith('-'))
                {
                    if (arg is "--staged" or "-S") hasStaged = true;
                    else if (arg is "--worktree" or "-W") hasWorktree = true;
                    else if (ShortFlagBundleRegex().IsMatch(arg))
                    {
                        if (arg.Contains('S')) hasStaged = true;
                        if (arg.Contains('W')) hasWorktree = true;
                    }
                    continue;
                }

                targets.Add(arg);
            }

            var modifiesWorktree = hasWorktree || !hasStaged;
            if (modifiesWorktree && targets.Any(IsDotWorktreeTarget))
            {
                return "[SDLC Guardrail] Destructive 'git restore .' discards all unstaged worktree changes and is blocked. Use targeted file paths or require explicit user confirmation.";
            }

            return null;
        }

        if (subcmd == "branch")
        {
            var hasDelete = false;
            var hasForce = false;
            var hasForceDelete = false;
            var afterDoubleDash = false;
            var branches = new List<string>();

            for (var j = i + 1; j < tokens.Count; j++)
            {
                var arg = tokens[j].Text;
                if (!afterDoubleDash && string.Equals(arg, "--", StringComparison.Ordinal))
                {
                    afterDoubleDash = true;
                    continue;
                }

                if (!afterDoubleDash && GitBranchValueFlags.Contains(arg))
                {
                    j++;
                    continue;
                }

                if (!afterDoubleDash && arg.StartsWith('-'))
                {
                    if (string.Equals(arg, "-D", StringComparison.Ordinal)) hasForceDelete = true;
                    else if (arg is "-d" or "--delete") hasDelete = true;
                    else if (arg is "-f" or "--force") hasForce = true;
                    else if (ShortFlagBundleRegex().IsMatch(arg))
                    {
                        if (arg.Contains('D')) hasForceDelete = true;
                        if (arg.Contains('d')) hasDelete = true;
                        if (arg.Contains('f')) hasForce = true;
                    }
                    continue;
                }

                branches.Add(arg);
            }

            if (hasForceDelete || (hasDelete && hasForce))
            {
                foreach (var branch in branches)
                {
                    var normalized = StripRefsHeadsPrefix(branch).Trim();
                    if (ProtectedBranches.Contains(normalized))
                    {
                        return $"[SDLC Guardrail] Force-deleting protected branch '{branch}' is blocked.";
                    }
                }
            }

            return null;
        }

        if (subcmd == "stash")
        {
            for (var j = i + 1; j < tokens.Count; j++)
            {
                var arg = tokens[j].Text;
                if (string.Equals(arg, "--", StringComparison.Ordinal)) break;
                if (arg.StartsWith('-')) continue;
                if (string.Equals(arg, "clear", StringComparison.OrdinalIgnoreCase))
                {
                    return "[SDLC Guardrail] Destructive 'git stash clear' wipes all stashed work and is blocked. Require explicit user confirmation.";
                }
                break;
            }

            return null;
        }

        if (subcmd != "push")
        {
            return null;
        }

        i++;
        var positional = new List<string>();
        var endOfFlags = false;
        var isForcePush = false;
        while (i < tokens.Count)
        {
            var t = tokens[i].Text;
            if (!endOfFlags && string.Equals(t, "--", StringComparison.Ordinal))
            {
                endOfFlags = true;
                i++;
                continue;
            }

            if (!endOfFlags && GitPushValueFlags.Contains(t))
            {
                i += 2;
                continue;
            }

            if (!endOfFlags &&
                (t is "-f" or "--force" or "--force-with-lease" or "--force-if-includes" ||
                 t.StartsWith("--force-with-lease=", StringComparison.Ordinal) ||
                 (ShortFlagBundleRegex().IsMatch(t) && t.Contains('f'))))
            {
                isForcePush = true;
                i++;
                continue;
            }

            if (!endOfFlags && t.StartsWith('-'))
            {
                i++;
                continue;
            }

            if (t.StartsWith('+'))
            {
                isForcePush = true;
            }

            positional.Add(t);
            i++;
        }

        if (isForcePush)
        {
            return "[SDLC Guardrail] Force push ('--force', '-f', '--force-with-lease', '--force-if-includes', or '+refspec') is blocked to prevent remote history loss.";
        }

        if (positional.Count <= 1)
        {
            var currentBranch = branchResolver(globalGitArgs, cwd, envOverrides);
            if (!string.IsNullOrWhiteSpace(currentBranch) && ProtectedBranches.Contains(currentBranch.Trim()))
            {
                return $"[SDLC Guardrail] Implicit git push while on protected branch '{currentBranch.Trim()}' is blocked. Switch to a feature branch and open a PR instead.";
            }

            if (positional.Count == 1)
            {
                var target = ExtractTargetBranch(positional[0]);
                if (ProtectedBranches.Contains(target))
                {
                    return $"[SDLC Guardrail] Direct git push to protected branch '{target}' is blocked. Push to a feature branch and open a PR instead.";
                }
            }

            return null;
        }

        for (var r = 1; r < positional.Count; r++)
        {
            var target = ExtractTargetBranch(positional[r]);
            if (ProtectedBranches.Contains(target))
            {
                return $"[SDLC Guardrail] Direct git push to protected branch '{target}' is blocked. Push to a feature branch and open a PR instead.";
            }
        }

        return null;
    }

    private static string? CheckRmCommand(List<ShellToken> tokens)
    {
        var hasRecursive = false;
        var hasForce = false;
        var afterDoubleDash = false;
        var targets = new List<string>();

        for (var i = 1; i < tokens.Count; i++)
        {
            var arg = tokens[i].Text;
            if (!afterDoubleDash && string.Equals(arg, "--", StringComparison.Ordinal))
            {
                afterDoubleDash = true;
                continue;
            }

            if (!afterDoubleDash && arg.StartsWith('-') && arg != "-")
            {
                if (string.Equals(arg, "--recursive", StringComparison.Ordinal)) hasRecursive = true;
                else if (string.Equals(arg, "--force", StringComparison.Ordinal)) hasForce = true;
                else if (ShortFlagBundleRegex().IsMatch(arg))
                {
                    if (arg.Contains('r') || arg.Contains('R')) hasRecursive = true;
                    if (arg.Contains('f')) hasForce = true;
                }
                continue;
            }

            targets.Add(arg);
        }

        if (hasRecursive && hasForce)
        {
            foreach (var target in targets)
            {
                if (IsDangerousWipePath(target))
                {
                    return $"[SDLC Guardrail] Destructive recursive force delete ('rm -rf {target}') is blocked to prevent catastrophic workspace/filesystem loss.";
                }
            }
        }

        return null;
    }

    private static string? CheckPowerShellDeleteCommand(List<ShellToken> tokens)
    {
        var hasRecursive = false;
        var hasForce = false;
        var rawTargets = new List<string>();

        for (var i = 1; i < tokens.Count; i++)
        {
            var arg = tokens[i].Text;
            var lower = arg.ToLowerInvariant();

            if (lower is "-path" or "-literalpath")
            {
                if (i + 1 < tokens.Count)
                {
                    rawTargets.Add(tokens[++i].Text);
                }
                continue;
            }

            if (lower.StartsWith("-path:", StringComparison.Ordinal) ||
                lower.StartsWith("-literalpath:", StringComparison.Ordinal))
            {
                var colonIdx = arg.IndexOf(':');
                var boundTarget = arg[(colonIdx + 1)..];
                if (boundTarget.Length > 0)
                {
                    rawTargets.Add(boundTarget);
                }
                continue;
            }

            if (PsDeleteIgnoredValueFlags.Contains(lower))
            {
                i++;
                continue;
            }

            if (arg.StartsWith('-') && arg != "-")
            {
                var colonIdx = lower.IndexOf(':');
                var flagName = colonIdx >= 0 ? lower[..colonIdx] : lower;
                var flagVal = colonIdx >= 0 ? lower[(colonIdx + 1)..] : null;
                var isDisabled = flagVal is "false" or "$false";
                if (!isDisabled && flagName.Length >= 2)
                {
                    if ("-recurse".StartsWith(flagName, StringComparison.Ordinal))
                    {
                        hasRecursive = true;
                    }
                    else if ("-force".StartsWith(flagName, StringComparison.Ordinal))
                    {
                        hasForce = true;
                    }
                }
                continue;
            }

            rawTargets.Add(arg);
        }

        if (hasRecursive && hasForce)
        {
            foreach (var rawTarget in rawTargets)
            {
                foreach (var part in rawTarget.Split(','))
                {
                    var candidate = part.Trim();
                    if (IsDangerousWipePath(candidate))
                    {
                        return $"[SDLC Guardrail] Destructive recursive force delete ('{tokens[0].Text} -Recurse -Force {candidate}') is blocked to prevent catastrophic workspace/filesystem loss.";
                    }
                }
            }
        }

        return null;
    }

    public static bool IsDangerousWipePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        return DangerousWipeExactPaths.Contains(trimmed) ||
               SlashesOnlyRegex().IsMatch(trimmed) ||
               WindowsDriveRootRegex().IsMatch(trimmed);
    }

    private static bool IsDotWorktreeTarget(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var trimmed = raw.Trim();
        return trimmed is "." or "./" or ".\\" or ":/";
    }

    private static string StripRefsHeadsPrefix(string value) =>
        value.StartsWith("refs/heads/", StringComparison.OrdinalIgnoreCase)
            ? value["refs/heads/".Length..]
            : value;

    private static string ExtractTargetBranch(string refspec)
    {
        var spec = refspec.StartsWith('+') ? refspec[1..] : refspec;
        var colonIdx = spec.IndexOf(':');
        if (colonIdx >= 0)
        {
            spec = spec[(colonIdx + 1)..];
        }

        return StripRefsHeadsPrefix(spec).Trim();
    }

    private static string? ResolveCurrentGitBranch(
        IReadOnlyList<string> globalGitArgs,
        string? cwd,
        IReadOnlyDictionary<string, string> envOverrides)
    {
        try
        {
            var psi = new ProcessStartInfo("git")
            {
                WorkingDirectory = string.IsNullOrWhiteSpace(cwd) ? Directory.GetCurrentDirectory() : cwd,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            psi.ArgumentList.Add("--no-pager");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("core.fsmonitor=false");
            foreach (var a in globalGitArgs)
            {
                psi.ArgumentList.Add(a);
            }
            psi.ArgumentList.Add("rev-parse");
            psi.ArgumentList.Add("--abbrev-ref");
            psi.ArgumentList.Add("HEAD");

            foreach (var kvp in envOverrides)
            {
                psi.Environment[kvp.Key] = kvp.Value;
            }

            using var proc = Process.Start(psi);
            if (proc is null) return null;
            var output = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(1500))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return null;
            }

            return proc.ExitCode == 0 ? output.Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractCommand(JsonElement root)
    {
        return TryGetNestedString(root, "tool_input", "CommandLine")
               ?? TryGetNestedString(root, "tool_input", "commandLine")
               ?? TryGetNestedString(root, "tool_input", "command")
               ?? TryGetNestedString(root, "tool_info", "command_line")
               ?? TryGetNestedString(root, "tool_info", "CommandLine")
               ?? TryGetNestedString(root, "input", "CommandLine")
               ?? TryGetNestedString(root, "arguments", "CommandLine");
    }

    private static string? ExtractCwd(JsonElement root)
    {
        return TryGetDirectString(root, "cwd")
               ?? TryGetDirectString(root, "working_directory")
               ?? TryGetNestedString(root, "tool_input", "cwd")
               ?? TryGetNestedString(root, "tool_info", "cwd");
    }

    private static string? TryGetDirectString(JsonElement obj, string propName)
    {
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propName, out var el) &&
            el.ValueKind == JsonValueKind.String)
        {
            var value = el.GetString();
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    private static string? TryGetNestedString(JsonElement obj, string outer, string inner)
    {
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(outer, out var outerEl) &&
            outerEl.ValueKind == JsonValueKind.Object &&
            outerEl.TryGetProperty(inner, out var innerEl) &&
            innerEl.ValueKind == JsonValueKind.String)
        {
            var value = innerEl.GetString();
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    private static bool HasClosingBacktick(string str, int startIdx)
    {
        for (var i = startIdx; i < str.Length; i++)
        {
            if (str[i] == '\\' && i + 1 < str.Length)
            {
                i++;
                continue;
            }

            if (str[i] == '`')
            {
                return true;
            }
        }

        return false;
    }

    private static List<string> SplitSegments(string commandLine)
    {
        var segments = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        var cmdSubDepth = 0;
        char? subQuote = null;
        var inBacktick = false;

        for (var i = 0; i < commandLine.Length; i++)
        {
            var ch = commandLine[i];
            var next = i + 1 < commandLine.Length ? commandLine[i + 1] : '\0';

            if (cmdSubDepth > 0)
            {
                if (subQuote == '\'')
                {
                    if (ch == '\'') subQuote = null;
                    current.Append(ch);
                    continue;
                }

                if (subQuote == '"')
                {
                    if (ch == '\\' && next is '"' or '\\')
                    {
                        current.Append(ch).Append(next);
                        i++;
                        continue;
                    }
                    if (ch == '"') subQuote = null;
                    current.Append(ch);
                    continue;
                }

                if (ch is '\'' or '"')
                {
                    subQuote = ch;
                    current.Append(ch);
                    continue;
                }

                if (ch == '(')
                {
                    cmdSubDepth++;
                    current.Append(ch);
                    continue;
                }

                if (ch == ')')
                {
                    cmdSubDepth--;
                    current.Append(ch);
                    continue;
                }

                current.Append(ch);
                continue;
            }

            if (inBacktick)
            {
                if (ch == '\\' && i + 1 < commandLine.Length)
                {
                    current.Append(ch).Append(next);
                    i++;
                    continue;
                }

                if (ch == '`') inBacktick = false;
                current.Append(ch);
                continue;
            }

            if (quote == '\'')
            {
                if (ch == '\'') quote = null;
                current.Append(ch);
                continue;
            }

            if (quote == '"')
            {
                if (ch == '\\' && next is '"' or '\\' or '$' or '`')
                {
                    current.Append(ch).Append(next);
                    i++;
                    continue;
                }

                if (ch == '$' && next == '(')
                {
                    cmdSubDepth = 1;
                    subQuote = null;
                    current.Append(ch).Append(next);
                    i++;
                    continue;
                }

                if (ch == '`' && HasClosingBacktick(commandLine, i + 1))
                {
                    inBacktick = true;
                    current.Append(ch);
                    continue;
                }

                if (ch == '"') quote = null;
                current.Append(ch);
                continue;
            }

            if (ch == '\\' && next is '$' or '`' or '\'' or '"' or '\\')
            {
                current.Append(ch).Append(next);
                i++;
                continue;
            }

            if (ch == '$' && next == '(')
            {
                cmdSubDepth = 1;
                subQuote = null;
                current.Append(ch).Append(next);
                i++;
                continue;
            }

            if (ch == '`' && HasClosingBacktick(commandLine, i + 1))
            {
                inBacktick = true;
                current.Append(ch);
                continue;
            }

            if (ch is '\'' or '"')
            {
                quote = ch;
                current.Append(ch);
                continue;
            }

            if (ch is ';' or '\n' or '\r')
            {
                var trimmed = current.ToString().Trim();
                if (trimmed.Length > 0) segments.Add(trimmed);
                current.Clear();
                continue;
            }

            if ((ch == '&' && next == '&') || (ch == '|' && next == '|'))
            {
                var trimmed = current.ToString().Trim();
                if (trimmed.Length > 0) segments.Add(trimmed);
                current.Clear();
                i++;
                continue;
            }

            if (ch == '|')
            {
                var trimmed = current.ToString().Trim();
                if (trimmed.Length > 0) segments.Add(trimmed);
                current.Clear();
                continue;
            }

            current.Append(ch);
        }

        var tail = current.ToString().Trim();
        if (tail.Length > 0)
        {
            segments.Add(tail);
        }

        return segments;
    }

    private static List<ShellToken> TokenizeSegment(string segment)
    {
        var tokens = new List<ShellToken>();
        var current = new StringBuilder();
        var inToken = false;
        var wasQuoted = false;
        char? quote = null;

        for (var i = 0; i < segment.Length; i++)
        {
            var ch = segment[i];
            var next = i + 1 < segment.Length ? segment[i + 1] : '\0';

            if (quote == '\'')
            {
                if (ch == '\'') quote = null;
                else current.Append(ch);
                inToken = true;
                continue;
            }

            if (quote == '"')
            {
                if (ch == '\\' && next is '"' or '\\')
                {
                    current.Append(next);
                    i++;
                }
                else if (ch == '"')
                {
                    quote = null;
                }
                else
                {
                    current.Append(ch);
                }

                inToken = true;
                continue;
            }

            if (ch is '\'' or '"')
            {
                quote = ch;
                wasQuoted = true;
                inToken = true;
                continue;
            }

            if (ch is ' ' or '\t')
            {
                if (inToken)
                {
                    tokens.Add(new ShellToken(current.ToString(), wasQuoted));
                    current.Clear();
                    inToken = false;
                    wasQuoted = false;
                }
                continue;
            }

            current.Append(ch);
            inToken = true;
        }

        if (inToken)
        {
            tokens.Add(new ShellToken(current.ToString(), wasQuoted));
        }

        return tokens;
    }

    private static string NormalizeExeName(string raw)
    {
        var lastSlash = raw.LastIndexOfAny(['/', '\\']);
        var baseName = (lastSlash >= 0 ? raw[(lastSlash + 1)..] : raw).ToLowerInvariant();
        if (baseName.EndsWith(".exe", StringComparison.Ordinal) ||
            baseName.EndsWith(".cmd", StringComparison.Ordinal) ||
            baseName.EndsWith(".bat", StringComparison.Ordinal) ||
            baseName.EndsWith(".ps1", StringComparison.Ordinal))
        {
            return baseName[..^4];
        }

        return baseName;
    }

    private static (List<ShellToken> Tokens, Dictionary<string, string> EnvOverrides) StripLeadingPrefixes(List<ShellToken> tokens)
    {
        var idx = 0;
        var envOverrides = new Dictionary<string, string>(StringComparer.Ordinal);

        void RecordEnvAssignment(string text)
        {
            var eqIdx = text.IndexOf('=');
            if (eqIdx > 0)
            {
                var key = text[..eqIdx];
                var val = text[(eqIdx + 1)..];
                if (key is "GIT_DIR" or "GIT_WORK_TREE")
                {
                    envOverrides[key] = val;
                }
            }
        }

        while (idx < tokens.Count)
        {
            var tok = tokens[idx];
            if (!tok.Quoted && string.Equals(tok.Text, "&", StringComparison.Ordinal))
            {
                idx++;
                continue;
            }

            if (!tok.Quoted && EnvAssignmentRegex().IsMatch(tok.Text))
            {
                RecordEnvAssignment(tok.Text);
                idx++;
                continue;
            }

            var exe = NormalizeExeName(tok.Text);
            if (CommandWrappers.Contains(exe) && idx + 1 < tokens.Count)
            {
                idx++;
                while (idx < tokens.Count &&
                       !tokens[idx].Quoted &&
                       (tokens[idx].Text.StartsWith('-') || EnvAssignmentRegex().IsMatch(tokens[idx].Text)))
                {
                    if (EnvAssignmentRegex().IsMatch(tokens[idx].Text))
                    {
                        RecordEnvAssignment(tokens[idx].Text);
                    }
                    idx++;
                }
                continue;
            }

            break;
        }

        return (tokens.GetRange(idx, tokens.Count - idx), envOverrides);
    }

    private static string? ExtractDirectoryChangeTarget(List<ShellToken> tokens)
    {
        for (var i = 1; i < tokens.Count; i++)
        {
            var t = tokens[i].Text;
            var lower = t.ToLowerInvariant();
            if (lower is "--" or "-path" or "-literalpath")
            {
                return i + 1 < tokens.Count ? tokens[i + 1].Text : null;
            }

            if (lower == "/d")
            {
                continue;
            }

            if (t.StartsWith('-') && t != "-")
            {
                continue;
            }

            return t;
        }

        return null;
    }

    private static bool IsPowerShellEncodedFlag(string flag) =>
        string.Equals(flag, "-ec", StringComparison.Ordinal) ||
        (flag.StartsWith("-e", StringComparison.Ordinal) &&
         "-encodedcommand".StartsWith(flag, StringComparison.Ordinal));

    private static string? DecodePowerShellEncodedCommand(string rawPayload)
    {
        var trimmed = rawPayload.Trim();
        if (trimmed.Length == 0 || trimmed.Length % 4 != 0 || !Base64PayloadRegex().IsMatch(trimmed))
        {
            return null;
        }

        try
        {
            var buf = Convert.FromBase64String(trimmed);
            if (buf.Length == 0 || buf.Length % 2 != 0)
            {
                return null;
            }

            var decoded = Encoding.Unicode.GetString(buf).Replace("\0", string.Empty, StringComparison.Ordinal).Trim();
            return decoded.Length > 0 ? decoded : null;
        }
        catch
        {
            return null;
        }
    }

    private static List<string> ExtractCommandSubstitutions(string segment)
    {
        var results = new List<string>();
        char? quote = null;

        for (var i = 0; i < segment.Length; i++)
        {
            var ch = segment[i];
            var next = i + 1 < segment.Length ? segment[i + 1] : '\0';

            if (quote == '\'')
            {
                if (ch == '\'') quote = null;
                continue;
            }

            if (quote == '"')
            {
                if (ch == '\\' && next is '"' or '\\' or '$' or '`')
                {
                    i++;
                    continue;
                }
                if (ch == '"')
                {
                    quote = null;
                    continue;
                }
            }
            else
            {
                if (ch == '\\' && next is '$' or '`' or '\'' or '"' or '\\')
                {
                    i++;
                    continue;
                }
                if (ch is '\'' or '"')
                {
                    quote = ch;
                    continue;
                }
            }

            if (ch == '$' && next == '(')
            {
                var j = i + 2;
                var parenDepth = 1;
                char? innerQuote = null;

                while (j < segment.Length && parenDepth > 0)
                {
                    var c = segment[j];
                    var cn = j + 1 < segment.Length ? segment[j + 1] : '\0';

                    if (innerQuote == '\'')
                    {
                        if (c == '\'') innerQuote = null;
                        j++;
                        continue;
                    }

                    if (innerQuote == '"')
                    {
                        if (c == '\\' && cn is '"' or '\\')
                        {
                            j += 2;
                            continue;
                        }
                        if (c == '"') innerQuote = null;
                        j++;
                        continue;
                    }

                    if (c is '\'' or '"') innerQuote = c;
                    else if (c == '(') parenDepth++;
                    else if (c == ')') parenDepth--;
                    j++;
                }

                if (parenDepth == 0)
                {
                    var inner = segment[(i + 2)..(j - 1)].Trim();
                    if (inner.Length > 0)
                    {
                        results.Add(inner);
                    }
                    i = j - 1;
                }
                continue;
            }

            if (ch == '`')
            {
                var j = i + 1;
                while (j < segment.Length)
                {
                    if (segment[j] == '\\' && j + 1 < segment.Length)
                    {
                        j += 2;
                        continue;
                    }

                    if (segment[j] == '`') break;
                    j++;
                }

                if (j < segment.Length && segment[j] == '`')
                {
                    var inner = segment[(i + 1)..j].Trim();
                    if (inner.Length > 0)
                    {
                        results.Add(inner);
                    }
                    i = j;
                }
            }
        }

        return results;
    }
}
