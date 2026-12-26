using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Haspra.Core.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Haspra.Security;

public sealed class SdlcGuardrailBridge(
    IOptions<HaspraOptions> options,
    IWorkspacePathGuard pathGuard,
    ILogger<SdlcGuardrailBridge> logger,
    ISdlcBundleConfigStore? bundleConfigStore = null,
    IOutputRedactor? outputRedactor = null) : ISdlcGuardrailBridge
{
    private readonly IOutputRedactor _outputRedactor = outputRedactor ?? new OutputRedactor();
    private string? CurrentBundlePath => bundleConfigStore is not null
        ? bundleConfigStore.CurrentPath
        : options.Value.SdlcBundlePath;
    private bool IsBuiltInGuardrailEnabled =>
        (bundleConfigStore?.UseBuiltInSdlcPack ?? options.Value.UseBuiltInSdlcPack) == true;
    private static readonly HashSet<string> AllowedExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "dotnet",
        "npm",
        "node",
        "python",
        "git"
    };

    private static readonly HashSet<string> AllowedGitReadOnlySubcommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "status",
        "rev-parse",
        "branch",
        "merge-base",
        "describe"
    };

    private static readonly HashSet<string> AllowedGitBranchReadOnlyFlags = new(StringComparer.Ordinal)
    {
        "--show-current",
        "--list",
        "-l",
        "-a",
        "--all",
        "-r",
        "--remotes",
        "-v",
        "-vv",
        "--verbose",
        "--no-color",
        "--color=never"
    };

    private static readonly HashSet<string> AllowedGitStatusReadOnlyFlags = new(StringComparer.Ordinal)
    {
        "--short",
        "--branch",
        "--porcelain",
        "--porcelain=v1",
        "--porcelain=v2",
        "--long",
        "--untracked-files",
        "--untracked-files=no",
        "--untracked-files=normal",
        "--untracked-files=all",
        "--ahead-behind",
        "--no-ahead-behind",
        "--no-renames",
        "--show-stash",
        "--ignored",
        "--ignored=no",
        "--ignored=traditional",
        "--ignored=matching",
        "--ignore-submodules",
        "--ignore-submodules=none",
        "--ignore-submodules=untracked",
        "--ignore-submodules=dirty",
        "--ignore-submodules=all",
        "--no-column",
        "--null",
        "-s",
        "-b",
        "-z",
        "-u",
        "-uno",
        "-unormal",
        "-uall"
    };

    private static readonly HashSet<string> AllowedVerifyGateFlags = new(StringComparer.Ordinal)
    {
        "--skip-security",
        "--strict"
    };

    private static readonly HashSet<string> AllowedNpmStandaloneInfoFlags = new(StringComparer.Ordinal)
    {
        "--version",
        "-v",
        "--help",
        "-h"
    };

    private static readonly HashSet<string> AllowedNpmSubcommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "run",
        "run-script",
        "test",
        "t",
        "ls",
        "list",
        "outdated",
        "audit",
        "pack",
        "version",
        "view",
        "info",
        "why",
        "explain",
        "prune",
        "dedupe",
        "start",
        "stop",
        "restart",
        "check",
        "lint",
        "build"
    };

    private static readonly HashSet<string> AllowedDotnetStandaloneInfoFlags = new(StringComparer.Ordinal)
    {
        "--version",
        "--info",
        "--list-sdks",
        "--list-runtimes",
        "--help",
        "-h"
    };

    private static readonly HashSet<string> AllowedDotnetSubcommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "build",
        "test",
        "format",
        "restore",
        "clean",
        "list",
        "pack",
        "publish"
    };

    private static readonly HashSet<string> AllowedMsBuildProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "Configuration",
        "Platform",
        "TargetFramework",
        "TargetFrameworks",
        "RuntimeIdentifier",
        "TreatWarningsAsErrors",
        "NoWarn",
        "WarningsAsErrors",
        "WarningsNotAsErrors",
        "UseSharedCompilation",
        "ContinuousIntegrationBuild",
        "Deterministic",
        "PublishSingleFile",
        "SelfContained",
        "PublishTrimmed",
        "PublishReadyToRun",
        "IncludeNativeLibrariesForSelfExtract",
        "DebugType",
        "DebugSymbols",
        "Optimize",
        "AnalysisLevel",
        "EnforceCodeStyleInBuild",
        "RunAnalyzers",
        "RunAnalyzersDuringBuild",
        "Nullable",
        "Version",
        "AssemblyVersion",
        "FileVersion",
        "InformationalVersion",
        "PackageVersion",
        "VersionPrefix",
        "VersionSuffix",
        "BuildInParallel",
        "RestoreLockedMode",
        "CollectCoverage"
    };

    private static readonly string[] SensitiveEnvPrefixes =
    [
        "HASPRA_",
        "AWS_",
        "AZURE_",
        "OPENAI_",
        "GEMINI_",
        "CLOUDFLARE_",
        "ANTHROPIC_",
        "GOOGLE_API_"
    ];

    private static readonly HashSet<string> SensitiveEnvExactKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "GITHUB_TOKEN",
        "GH_TOKEN",
        "NPM_TOKEN",
        "NUGET_API_KEY"
    };

    /// <summary>
    /// Guardrail script execution timeout in milliseconds (default 5000 ms).
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public int TimeoutMilliseconds { get; set; } = 5000;

    /// <summary>
    /// Node executable name or path (defaults to "node").
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public string NodeExecutable { get; set; } = "node";

    public string GuardrailStatus
    {
        get
        {
            var bundlePath = CurrentBundlePath;
            if (string.IsNullOrWhiteSpace(bundlePath))
            {
                return IsBuiltInGuardrailEnabled ? "BuiltIn" : "SilentSkip";
            }

            return ResolveDualLayoutScriptPath(bundlePath, "hooks", "sdlc-guardrails.mjs") is not null
                ? "Linked"
                : "MissingScript";
        }
    }

    public async Task<Result<GuardrailEvaluationResult>> EvaluateAndResolveAsync(
        GuardrailCommandSpec spec,
        CancellationToken ct = default)
    {
        var rulesChecked = new List<string> { "gate2-allowlist", "gate2-anti-bypass" };

        var hasPreset = !string.IsNullOrWhiteSpace(spec.Preset);
        var hasExecutable = !string.IsNullOrWhiteSpace(spec.Executable);

        if (hasPreset == hasExecutable)
        {
            return Result<GuardrailEvaluationResult>.Failure(
                HaspraErrorCodes.ValidationFailed,
                1,
                "run_checks requires either 'preset' OR 'executable' (mutually exclusive).");
        }

        string resolvedExe;
        List<string> resolvedArgs;
        var useNativeVerifyGate = false;

        if (hasPreset)
        {
            var presetRes = ResolvePresetCommand(spec, rulesChecked);
            if (presetRes.IsFailure)
            {
                return Result<GuardrailEvaluationResult>.Failure(presetRes.Error!);
            }

            (resolvedExe, resolvedArgs, useNativeVerifyGate) = presetRes.Value;
        }
        else
        {
            var staticRes = ValidateStaticExecutableCommand(
                spec.Executable!,
                spec.Arguments ?? [],
                spec.WorkspaceRootPath,
                spec.WorkingDirectory,
                rulesChecked);
            if (staticRes.IsFailure)
            {
                return Result<GuardrailEvaluationResult>.Failure(staticRes.Error!);
            }

            (resolvedExe, resolvedArgs) = staticRes.Value;
        }

        var commandLine = useNativeVerifyGate
            ? $"verify_gate (native){(resolvedArgs.Count > 0 ? " " + string.Join(' ', resolvedArgs) : string.Empty)}"
            : FormatCommandLine(resolvedExe, resolvedArgs);
        var bundlePath = CurrentBundlePath;

        if (string.IsNullOrWhiteSpace(bundlePath))
        {
            if (IsBuiltInGuardrailEnabled)
            {
                if (!useNativeVerifyGate)
                {
                    var denyReason = BuiltInSdlcGuardrailEvaluator.EvaluateCommandLine(
                        commandLine,
                        new BuiltInGuardrailOptions { Cwd = spec.WorkingDirectory });
                    if (denyReason is not null)
                    {
                        return Result<GuardrailEvaluationResult>.Failure(
                            HaspraErrorCodes.GuardrailBlocked,
                            2,
                            denyReason);
                    }
                }

                rulesChecked.Add("builtin-sdlc-guardrails");
            }

            return Result<GuardrailEvaluationResult>.Success(new GuardrailEvaluationResult(
                ResolvedExecutable: resolvedExe,
                ResolvedArguments: resolvedArgs,
                CommandLineSummary: commandLine,
                RulesChecked: rulesChecked,
                UsedSdlcScript: false,
                UseNativeVerifyGate: useNativeVerifyGate));
        }

        var guardrailScriptPath = ResolveDualLayoutScriptPath(bundlePath, "hooks", "sdlc-guardrails.mjs");
        if (guardrailScriptPath is null)
        {
            return Result<GuardrailEvaluationResult>.Failure(
                HaspraErrorCodes.GuardrailUnavailable,
                2,
                $"Fail-closed: SdlcBundlePath is configured ('{bundlePath}') but hooks/sdlc-guardrails.mjs could not be found in flat, monorepo (plugins/antigravity-sdlc), or installed (config/plugins/antigravity-sdlc) layout.");
        }

        var scriptRes = await InvokeSdlcGuardrailsScriptAsync(
            guardrailScriptPath,
            spec.WorkingDirectory,
            commandLine,
            ct).ConfigureAwait(false);
        if (scriptRes.IsFailure)
        {
            return Result<GuardrailEvaluationResult>.Failure(scriptRes.Error!);
        }

        rulesChecked.Add("sdlc-guardrails.mjs");

        return Result<GuardrailEvaluationResult>.Success(new GuardrailEvaluationResult(
            ResolvedExecutable: resolvedExe,
            ResolvedArguments: resolvedArgs,
            CommandLineSummary: commandLine,
            RulesChecked: rulesChecked,
            UsedSdlcScript: true,
            UseNativeVerifyGate: false));
    }

    public static string? ResolveDualLayoutScriptPath(string bundleRoot, string subdir, string fileName) =>
        SdlcBundleLayoutResolver.ResolveScriptPath(bundleRoot, subdir, fileName);

    private Result<(string Executable, List<string> Arguments, bool UseNativeVerifyGate)> ResolvePresetCommand(
        GuardrailCommandSpec spec,
        List<string> rulesChecked)
    {
        var preset = spec.Preset!.Trim();
        if (!string.Equals(preset, "verify_gate", StringComparison.Ordinal))
        {
            return Result<(string, List<string>, bool)>.Failure(
                HaspraErrorCodes.ValidationFailed,
                1,
                $"Unsupported preset '{preset}'. Only 'verify_gate' is supported.");
        }

        var validatedFlags = new List<string>();
        if (spec.PresetFlags is not null)
        {
            foreach (var flag in spec.PresetFlags)
            {
                if (!AllowedVerifyGateFlags.Contains(flag))
                {
                    return Result<(string, List<string>, bool)>.Failure(
                        HaspraErrorCodes.GuardrailBlocked,
                        2,
                        $"Forbidden presetFlag '{flag}' for verify_gate. Allowed: --skip-security, --strict.");
                }

                if (!validatedFlags.Contains(flag, StringComparer.Ordinal))
                {
                    validatedFlags.Add(flag);
                }
            }
        }

        var bundlePath = CurrentBundlePath;
        if (string.IsNullOrWhiteSpace(bundlePath))
        {
            if (IsBuiltInGuardrailEnabled)
            {
                var nativeArgs = new List<string> { "--target-dir", ".", "--no-custom-commands" };
                nativeArgs.AddRange(validatedFlags);
                rulesChecked.Add("preset:verify_gate");
                rulesChecked.Add("verify_gate:native");
                rulesChecked.Add("verify_gate:no_custom_commands");
                return Result<(string, List<string>, bool)>.Success(("haspra-native-verify-gate", nativeArgs, true));
            }

            return Result<(string, List<string>, bool)>.Failure(
                HaspraErrorCodes.GuardrailUnavailable,
                2,
                "Preset 'verify_gate' requires either SdlcBundlePath or UseBuiltInSdlcPack to be configured.");
        }

        var verifyScript = ResolveDualLayoutScriptPath(bundlePath, "scripts", "verify-gate.mjs");
        if (verifyScript is null)
        {
            return Result<(string, List<string>, bool)>.Failure(
                HaspraErrorCodes.GuardrailUnavailable,
                2,
                $"Preset 'verify_gate' script (scripts/verify-gate.mjs) was not found under SdlcBundlePath '{bundlePath}'.");
        }

        var args = new List<string> { verifyScript, "--target-dir", spec.WorkspaceRootPath, "--no-custom-commands" };
        args.AddRange(validatedFlags);

        rulesChecked.Add("preset:verify_gate");
        rulesChecked.Add("verify_gate:no_custom_commands");
        return Result<(string, List<string>, bool)>.Success((NodeExecutable, args, false));
    }

    private Result<(string Executable, List<string> Arguments)> ValidateStaticExecutableCommand(
        string rawExecutable,
        IReadOnlyList<string> rawArguments,
        string workspaceRootPath,
        string workingDirectory,
        List<string> rulesChecked)
    {
        var exe = rawExecutable.Trim();
        if (exe.Contains('/') || exe.Contains('\\') || exe.Contains('\0') || exe.Contains('\r') || exe.Contains('\n'))
        {
            return Result<(string, List<string>)>.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                $"Executable must be a bare allowlisted command name without path separators: '{rawExecutable}'.");
        }

        if (!AllowedExecutables.Contains(exe))
        {
            return Result<(string, List<string>)>.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                $"Executable '{exe}' is not in the Gate 2 allowlist (dotnet, npm, node, python, git).");
        }

        var normalizedExe = exe.ToLowerInvariant();
        var args = new List<string>(rawArguments.Count);
        foreach (var arg in rawArguments)
        {
            if (arg is null || arg.Contains('\0') || arg.Contains('\r') || arg.Contains('\n'))
            {
                return Result<(string, List<string>)>.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    "Command arguments cannot be null or contain control characters (NUL/CR/LF).");
            }

            args.Add(arg);
        }

        var policyResult = normalizedExe switch
        {
            "git" => ValidateGitReadOnlyArgs(args),
            "node" => ValidateNodeArgs(args),
            "python" => ValidatePythonArgs(args),
            "npm" => ValidateNpmArgs(args),
            "dotnet" => ValidateDotnetArgs(args),
            _ => Result.Success()
        };

        if (policyResult.IsFailure)
        {
            return Result<(string, List<string>)>.Failure(policyResult.Error!);
        }

        var pathArgResult = ValidateCommandPathArguments(normalizedExe, args, workspaceRootPath, workingDirectory);
        if (pathArgResult.IsFailure)
        {
            return Result<(string, List<string>)>.Failure(pathArgResult.Error!);
        }

        rulesChecked.Add($"policy:{normalizedExe}");
        rulesChecked.Add("gate2-arg-path-guard");
        return Result<(string, List<string>)>.Success((normalizedExe, args));
    }

    private Result ValidateGitReadOnlyArgs(IReadOnlyList<string> args)
    {
        string? subcommand = null;
        var subcommandIndex = -1;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (IsForbiddenGitFlag(arg))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Forbidden git flag blocked by Gate 2 anti-bypass policy: '{arg}'.");
            }

            if (subcommand is null && !arg.StartsWith('-'))
            {
                subcommand = arg;
                subcommandIndex = i;
            }
        }

        if (string.IsNullOrWhiteSpace(subcommand) || !AllowedGitReadOnlySubcommands.Contains(subcommand))
        {
            return Result.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                $"Git subcommand '{subcommand ?? "(none)"}' is blocked. Allowed read-only subcommands: status, rev-parse, branch, merge-base, describe.");
        }

        if (subcommand.Equals("branch", StringComparison.OrdinalIgnoreCase))
        {
            for (var i = subcommandIndex + 1; i < args.Count; i++)
            {
                var arg = args[i];
                if (!AllowedGitBranchReadOnlyFlags.Contains(arg))
                {
                    return Result.Failure(
                        HaspraErrorCodes.GuardrailBlocked,
                        2,
                        $"Git branch argument '{arg}' is blocked (only read-only branch inspection flags are allowed).");
                }
            }
        }
        else
        {
            var isStatus = subcommand.Equals("status", StringComparison.OrdinalIgnoreCase);
            var afterDoubleDash = false;
            for (var i = subcommandIndex + 1; i < args.Count; i++)
            {
                var arg = args[i];
                if (arg == "--")
                {
                    afterDoubleDash = true;
                    continue;
                }

                if (!afterDoubleDash && arg.StartsWith('-'))
                {
                    if (isStatus && !IsAllowedGitStatusFlag(arg))
                    {
                        return Result.Failure(
                            HaspraErrorCodes.GuardrailBlocked,
                            2,
                            $"Git status flag '{arg}' is blocked (only safe read-only status flags are allowed).");
                    }

                    continue;
                }

                if (IsGitSecretTarget(arg))
                {
                    return Result.Failure(
                        HaspraErrorCodes.GuardrailBlocked,
                        2,
                        $"Git argument '{arg}' targets a Hard Secret Denylist path and is blocked by Gate 2.");
                }
            }
        }

        return Result.Success();
    }

    private static bool IsAllowedGitStatusFlag(string arg)
    {
        if (AllowedGitStatusReadOnlyFlags.Contains(arg))
        {
            return true;
        }

        if (arg.Length > 2 && arg[0] == '-' && arg[1] != '-')
        {
            for (var i = 1; i < arg.Length; i++)
            {
                if (arg[i] is not ('s' or 'b' or 'z'))
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    private bool IsGitSecretTarget(string rawArg)
    {
        if (string.IsNullOrWhiteSpace(rawArg))
        {
            return false;
        }

        var candidate = StripGitPathspecMagic(rawArg);
        if (pathGuard.IsSecretPath(candidate))
        {
            return true;
        }

        var firstColon = candidate.IndexOf(':');
        if (firstColon >= 0 && firstColon + 1 < candidate.Length)
        {
            var afterFirst = StripGitPathspecMagic(candidate[(firstColon + 1)..]);
            if (pathGuard.IsSecretPath(afterFirst))
            {
                return true;
            }

            var lastColon = candidate.LastIndexOf(':');
            if (lastColon > firstColon && lastColon + 1 < candidate.Length)
            {
                var afterLast = StripGitPathspecMagic(candidate[(lastColon + 1)..]);
                if (pathGuard.IsSecretPath(afterLast))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string StripGitPathspecMagic(string arg)
    {
        if (arg.StartsWith(":(", StringComparison.Ordinal))
        {
            var closeParen = arg.IndexOf(')');
            if (closeParen > 1 && closeParen + 1 < arg.Length)
            {
                return arg[(closeParen + 1)..];
            }
        }

        return arg;
    }

    private static bool IsForbiddenGitFlag(string arg)
    {
        if (arg == "-c" ||
            (arg.StartsWith("-c", StringComparison.Ordinal) && arg.Length > 2 && !arg.StartsWith("--", StringComparison.Ordinal)))
        {
            return true;
        }

        if (arg == "-C" ||
            (arg.StartsWith("-C", StringComparison.Ordinal) && arg.Length > 2 && !arg.StartsWith("--", StringComparison.Ordinal)))
        {
            return true;
        }

        if (arg == "-O" ||
            (arg.StartsWith("-O", StringComparison.Ordinal) && arg.Length > 2 && !arg.StartsWith("--", StringComparison.Ordinal)))
        {
            return true;
        }

        return arg.Equals("--output", StringComparison.OrdinalIgnoreCase) ||
               arg.StartsWith("--output=", StringComparison.OrdinalIgnoreCase) ||
               arg.Equals("--textconv", StringComparison.OrdinalIgnoreCase) ||
               arg.Equals("--config-env", StringComparison.OrdinalIgnoreCase) ||
               arg.StartsWith("--config-env=", StringComparison.OrdinalIgnoreCase) ||
               arg.Equals("--git-dir", StringComparison.OrdinalIgnoreCase) ||
               arg.StartsWith("--git-dir=", StringComparison.OrdinalIgnoreCase) ||
               arg.Equals("--work-tree", StringComparison.OrdinalIgnoreCase) ||
               arg.StartsWith("--work-tree=", StringComparison.OrdinalIgnoreCase) ||
               arg.Equals("--exec-path", StringComparison.OrdinalIgnoreCase) ||
               arg.StartsWith("--exec-path=", StringComparison.OrdinalIgnoreCase) ||
               arg.Equals("--ext-diff", StringComparison.OrdinalIgnoreCase) ||
               arg.Equals("--no-index", StringComparison.OrdinalIgnoreCase) ||
               arg.Equals("--upload-pack", StringComparison.OrdinalIgnoreCase) ||
               arg.StartsWith("--upload-pack=", StringComparison.OrdinalIgnoreCase) ||
               arg.Equals("--receive-pack", StringComparison.OrdinalIgnoreCase) ||
               arg.StartsWith("--receive-pack=", StringComparison.OrdinalIgnoreCase) ||
               arg.Equals("--super-prefix", StringComparison.OrdinalIgnoreCase) ||
               arg.StartsWith("--super-prefix=", StringComparison.OrdinalIgnoreCase) ||
               arg.Equals("--namespace", StringComparison.OrdinalIgnoreCase) ||
               arg.StartsWith("--namespace=", StringComparison.OrdinalIgnoreCase) ||
               arg.Equals("--orderfile", StringComparison.OrdinalIgnoreCase) ||
               arg.StartsWith("--orderfile=", StringComparison.OrdinalIgnoreCase) ||
               arg.Equals("--mailmap", StringComparison.OrdinalIgnoreCase) ||
               arg.StartsWith("--mailmap=", StringComparison.OrdinalIgnoreCase) ||
               arg.Equals("--attr-source", StringComparison.OrdinalIgnoreCase) ||
               arg.StartsWith("--attr-source=", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly HashSet<string> BlockedNodeLongOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "eval",
        "print",
        "require",
        "conditions",
        "import",
        "input-type",
        "loader",
        "experimental-loader",
        "env-file",
        "env-file-if-exists",
        "run",
        "test-reporter",
        "test-reporter-destination",
        "inspect",
        "inspect-brk",
        "inspect-port",
        "inspect-wait",
        "diagnostic-dir",
        "report-directory",
        "report-filename",
        "cpu-prof-dir",
        "heap-prof-dir",
        "redirect-warnings",
        "openssl-config"
    };

    private static readonly HashSet<string> KnownDotnetSingleDashMultiLetterSwitches = new(StringComparer.OrdinalIgnoreCase)
    {
        "nologo",
        "restore",
        "noRestore",
        "no-restore",
        "no-build",
        "no-dependencies",
        "no-incremental",
        "no-self-contained",
        "self-contained",
        "maxcpucount",
        "distributedLogger",
        "distributedFileLogger",
        "detailedSummary",
        "disable-build-servers",
        "diag",
        "dl",
        "dfl",
        "ds",
        "logger",
        "output",
        "out",
        "orc",
        "outputResultsCache",
        "restoreProperty",
        "rp",
        "report",
        "results-directory",
        "runtime",
        "source",
        "settings",
        "sc",
        "os"
    };

    private static Result ValidateNodeArgs(IReadOnlyList<string> args)
    {
        foreach (var arg in args)
        {
            if (arg == "--") break;

            if (arg.StartsWith("--", StringComparison.Ordinal) && arg.Length > 2)
            {
                var eqIdx = arg.IndexOf('=');
                var rawName = eqIdx >= 0 ? arg[2..eqIdx] : arg[2..];
                var normalizedName = rawName.Replace('_', '-');
                if (BlockedNodeLongOptions.Contains(normalizedName))
                {
                    return Result.Failure(
                        HaspraErrorCodes.GuardrailBlocked,
                        2,
                        $"Forbidden node flag blocked by Gate 2 anti-bypass policy: '{arg}'.");
                }

                continue;
            }

            if (arg.Equals("-e", StringComparison.Ordinal) ||
                arg.Equals("-p", StringComparison.Ordinal) ||
                arg.Equals("-r", StringComparison.Ordinal) ||
                arg.Equals("-C", StringComparison.Ordinal))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Forbidden node flag blocked by Gate 2 anti-bypass policy: '{arg}'.");
            }

            // Combined short flags like -pe, -er, -pr, or attached -C...
            if (arg.Length > 2 && arg[0] == '-' && arg[1] != '-')
            {
                var flags = arg[1..];
                if (flags.Contains('e') || flags.Contains('p') || flags.Contains('r') || flags.Contains('C'))
                {
                    return Result.Failure(
                        HaspraErrorCodes.GuardrailBlocked,
                        2,
                        $"Forbidden combined node short flag blocked by Gate 2 anti-bypass policy: '{arg}'.");
                }
            }
        }

        return Result.Success();
    }

    private static Result ValidatePythonArgs(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg == "--") break;

            // Long option taking a separate argument value (skip value and keep scanning flags)
            if (arg.Equals("--check-hash-based-pycs", StringComparison.OrdinalIgnoreCase))
            {
                i++;
                continue;
            }

            if (arg.StartsWith("--check-hash-based-pycs=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Stop at true script path (or bare "-" stdin marker) so script arguments can use -c / -m freely
            if (!arg.StartsWith('-') || arg == "-") break;

            // Other long options (e.g. --version, --help)
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            // Combined or single short flags scanned character-by-character matching CPython _PyOS_GetOpt
            var flags = arg[1..];
            for (var idx = 0; idx < flags.Length; idx++)
            {
                var ch = flags[idx];
                if (ch is 'c' or 'm')
                {
                    return Result.Failure(
                        HaspraErrorCodes.GuardrailBlocked,
                        2,
                        $"Forbidden python flag blocked by Gate 2 anti-bypass policy: '{arg}'.");
                }

                if (ch is 'W' or 'X')
                {
                    if (idx == flags.Length - 1)
                    {
                        // Trailing W/X consumes the next separate argument value (e.g. -W ignore, -uW ignore, -BX utf8)
                        if (ch == 'X' && i + 1 < args.Count && IsForbiddenPythonXOption(args[i + 1]))
                        {
                            return Result.Failure(
                                HaspraErrorCodes.GuardrailBlocked,
                                2,
                                $"Forbidden python -X option blocked by Gate 2 anti-bypass policy: '{args[i + 1]}'.");
                        }

                        i++;
                    }
                    else
                    {
                        var trailing = flags[(idx + 1)..];
                        if (ch == 'X' && IsForbiddenPythonXOption(trailing))
                        {
                            return Result.Failure(
                                HaspraErrorCodes.GuardrailBlocked,
                                2,
                                $"Forbidden python -X option blocked by Gate 2 anti-bypass policy: '{arg}'.");
                        }

                        if (idx > 0 && (trailing.Contains('c') || trailing.Contains('m')))
                        {
                            // Combined short flag with attached W/X value (e.g. -BWc): conservatively reject if trailing contains c/m
                            return Result.Failure(
                                HaspraErrorCodes.GuardrailBlocked,
                                2,
                                $"Forbidden python short flag blocked by Gate 2 anti-bypass policy: '{arg}'.");
                        }
                    }

                    // Remaining characters in this token are the attached value for -W/-X
                    break;
                }
            }
        }

        return Result.Success();
    }

    private static bool IsForbiddenPythonXOption(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Equals("pycache_prefix", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("pycache_prefix=", StringComparison.OrdinalIgnoreCase);
    }

    private static Result ValidateNpmArgs(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            return Result.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                "npm invocation requires an allowlisted subcommand or standalone info flag (--version, -v, --help, -h).");
        }

        if (args.Count == 1 && AllowedNpmStandaloneInfoFlags.Contains(args[0]))
        {
            return Result.Success();
        }

        var subcommand = args[0];
        if (string.IsNullOrWhiteSpace(subcommand) || subcommand.StartsWith('-'))
        {
            return Result.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                $"Leading npm flag '{subcommand}' before subcommand is blocked by Gate 2 anti-bypass policy.");
        }

        if (!AllowedNpmSubcommands.Contains(subcommand))
        {
            return Result.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                $"npm subcommand '{subcommand}' is blocked by Gate 2 anti-bypass policy.");
        }

        for (var i = 1; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg == "--") break;

            if (IsForbiddenNpmFlag(arg))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Forbidden npm flag blocked by Gate 2 anti-bypass policy: '{arg}'.");
            }
        }

        return Result.Success();
    }

    private static bool IsForbiddenNpmFlag(string arg)
    {
        if (string.IsNullOrEmpty(arg) || !arg.StartsWith('-') || arg == "-" || arg == "--")
        {
            return false;
        }

        var eqIdx = arg.IndexOf('=');
        var flagPart = eqIdx >= 0 ? arg[..eqIdx] : arg;
        var isDoubleDash = flagPart.StartsWith("--", StringComparison.Ordinal);
        var name = isDoubleDash ? flagPart[2..] : flagPart[1..];
        if (name.Length == 0)
        {
            return false;
        }

        // @npmcli/config (nopt) accepts both --flag and -flag as well as unique prefix abbreviations
        if (IsNoptLongOptionMatch(name, "node-options", minPrefixLen: 3) ||
            IsNoptLongOptionMatch(name, "script-shell", minPrefixLen: 3) ||
            IsNoptLongOptionMatch(name, "prefix", minPrefixLen: 5) ||
            IsNoptLongOptionMatch(name, "userconfig", minPrefixLen: 5) ||
            IsNoptLongOptionMatch(name, "globalconfig", minPrefixLen: 7))
        {
            return true;
        }

        // Single-dash short flag or combined short bundle containing -C (--prefix), e.g. -C, -C../x, -sC
        return !isDoubleDash && name.Contains('C', StringComparison.Ordinal);
    }

    private static bool IsNoptLongOptionMatch(string name, string fullOption, int minPrefixLen) =>
        name.Length >= minPrefixLen &&
        name.Length <= fullOption.Length &&
        fullOption.StartsWith(name, StringComparison.OrdinalIgnoreCase);

    private static Result ValidateDotnetArgs(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            return Result.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                "dotnet invocation requires an allowlisted subcommand or standalone info flag (--version, --info, --list-sdks, --list-runtimes, --help, -h).");
        }

        if (args.Count == 1 && AllowedDotnetStandaloneInfoFlags.Contains(args[0]))
        {
            return Result.Success();
        }

        var subcommand = args[0];
        if (string.IsNullOrWhiteSpace(subcommand) ||
            subcommand.StartsWith('-') ||
            subcommand.StartsWith('/') ||
            subcommand.StartsWith('@'))
        {
            return Result.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                $"Leading dotnet flag '{subcommand}' before subcommand is blocked by Gate 2 anti-bypass policy.");
        }

        if (!AllowedDotnetSubcommands.Contains(subcommand))
        {
            return Result.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                $"dotnet subcommand '{subcommand}' is blocked by Gate 2 allowlist policy. Allowed: build, test, format, restore, clean, list, pack, publish.");
        }

        var isTestSubcommand = subcommand.Equals("test", StringComparison.OrdinalIgnoreCase);

        for (var i = 1; i < args.Count; i++)
        {
            var arg = args[i];

            if (arg.StartsWith('@'))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"MSBuild response file '{arg}' is blocked by Gate 2 anti-bypass policy.");
            }

            if (isTestSubcommand &&
                (arg.Contains("TestAdaptersPaths", StringComparison.OrdinalIgnoreCase) ||
                 arg.Contains("DataCollectionRunSettings", StringComparison.OrdinalIgnoreCase) ||
                 arg.Contains("CodeBase", StringComparison.OrdinalIgnoreCase)))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Forbidden VSTest RunSettings override '{arg}' is blocked by Gate 2 anti-bypass policy.");
            }

            // System.CommandLine parses attached single-dash -s<path> on dotnet test as --settings <path>
            if (isTestSubcommand &&
                !arg.StartsWith("--", StringComparison.Ordinal) &&
                arg.Length > 2 &&
                arg[0] == '-' &&
                arg[1] is 's' or 'S')
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Forbidden dotnet loader/config switch '{arg}' is blocked by Gate 2 anti-bypass policy.");
            }

            if (!TryParseDotnetSwitch(arg, out var switchName, out var hasSeparator, out var payload))
            {
                continue;
            }

            if (MatchesSwitchName(switchName, "t") || MatchesSwitchName(switchName, "target"))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"MSBuild target override switch '{arg}' is blocked by Gate 2 anti-bypass policy.");
            }

            if (MatchesSwitchName(switchName, "test-adapter-path") ||
                MatchesSwitchName(switchName, "settings") ||
                MatchesSwitchName(switchName, "configfile") ||
                MatchesSwitchName(switchName, "vstest-logger") ||
                (isTestSubcommand && MatchesSwitchName(switchName, "s")))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Forbidden dotnet loader/config switch '{arg}' is blocked by Gate 2 anti-bypass policy.");
            }

            if (MatchesSwitchName(switchName, "p") ||
                MatchesSwitchName(switchName, "property") ||
                MatchesSwitchName(switchName, "rp") ||
                MatchesSwitchName(switchName, "restoreProperty"))
            {
                if (hasSeparator)
                {
                    if (!IsAllowedMsBuildPropertySpec(payload))
                    {
                        return Result.Failure(
                            HaspraErrorCodes.GuardrailBlocked,
                            2,
                            $"MSBuild property '{arg}' is not in the Gate 2 property allowlist.");
                    }
                }
                else
                {
                    if (i + 1 >= args.Count)
                    {
                        return Result.Failure(
                            HaspraErrorCodes.GuardrailBlocked,
                            2,
                            $"MSBuild property flag '{arg}' requires a Key=Value specification.");
                    }

                    var nextSpec = args[++i];
                    if (!IsAllowedMsBuildPropertySpec(nextSpec))
                    {
                        return Result.Failure(
                            HaspraErrorCodes.GuardrailBlocked,
                            2,
                            $"MSBuild property '{nextSpec}' is not in the Gate 2 property allowlist.");
                    }
                }
            }
        }

        return Result.Success();
    }

    private static bool TryParseDotnetSwitch(
        string arg,
        out ReadOnlySpan<char> name,
        out bool hasSeparator,
        out string payload)
    {
        name = default;
        hasSeparator = false;
        payload = string.Empty;

        if (arg.Length < 2)
        {
            return false;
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

        if (body.IsEmpty)
        {
            return false;
        }

        var colonIdx = body.IndexOf(':');
        var eqIdx = body.IndexOf('=');
        var sepIdx = colonIdx >= 0 && eqIdx >= 0 ? Math.Min(colonIdx, eqIdx) : Math.Max(colonIdx, eqIdx);

        if (sepIdx == 0)
        {
            return false;
        }

        if (sepIdx > 0)
        {
            name = body[..sepIdx];
            hasSeparator = true;
            payload = sepIdx + 1 < body.Length ? body[(sepIdx + 1)..].ToString() : string.Empty;
            return true;
        }

        name = body;
        return true;
    }

    private static bool IsSeparateDotnetPropertyFlag(string arg) =>
        arg.Equals("--p", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-p", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("/p", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--property", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-property", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("/property", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--rp", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-rp", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("/rp", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--restoreProperty", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-restoreProperty", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("/restoreProperty", StringComparison.OrdinalIgnoreCase);

    private static bool TryExtractDotnetPropertySpec(string arg, out string spec)
    {
        if (TrySplitDotnetSwitch(arg, allowEquals: true, out var name, out var payload) &&
            (MatchesSwitchName(name, "p") ||
             MatchesSwitchName(name, "property") ||
             MatchesSwitchName(name, "rp") ||
             MatchesSwitchName(name, "restoreProperty")))
        {
            spec = payload;
            return true;
        }

        spec = string.Empty;
        return false;
    }

    private static bool IsAllowedMsBuildPropertySpec(string propertySpec)
    {
        if (string.IsNullOrWhiteSpace(propertySpec))
        {
            return false;
        }

        var parts = propertySpec.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        foreach (var part in parts)
        {
            var eqIdx = part.IndexOf('=');
            if (eqIdx <= 0)
            {
                return false;
            }

            var key = part[..eqIdx].Trim();
            if (key.Length == 0 || !AllowedMsBuildProperties.Contains(key))
            {
                return false;
            }
        }

        return true;
    }

    private Result ValidateCommandPathArguments(
        string normalizedExe,
        IReadOnlyList<string> args,
        string workspaceRootPath,
        string workingDirectory)
    {
        var rootCheck = pathGuard.ValidateWorkspaceRootPath(workspaceRootPath);
        if (!rootCheck.IsAllowed)
        {
            return Result.Failure(rootCheck.Error!);
        }

        var canonicalRoot = rootCheck.ResolvedFullPath!;
        var effectiveWorkDir = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
            ? Path.GetFullPath(workingDirectory)
            : canonicalRoot;

        var workDirRelPrefix = string.Empty;
        var relWorkDir = Path.GetRelativePath(canonicalRoot, effectiveWorkDir).Replace('\\', '/');
        if (!string.IsNullOrEmpty(relWorkDir) && relWorkDir != "." && !relWorkDir.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relWorkDir))
        {
            workDirRelPrefix = relWorkDir.Trim('/');
        }

        var isGit = normalizedExe == "git";
        var isDotnet = normalizedExe == "dotnet";
        var afterDoubleDash = false;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (string.IsNullOrWhiteSpace(arg))
            {
                continue;
            }

            if (arg == "--")
            {
                afterDoubleDash = true;
                continue;
            }

            if (IsForbiddenFileUri(arg))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Argument '{arg}' contains a forbidden 'file:' URI scheme blocked by Gate 2.");
            }

            var anyEqIdx = arg.IndexOf('=');
            if (anyEqIdx >= 0 && anyEqIdx + 1 < arg.Length && IsForbiddenFileUri(arg[(anyEqIdx + 1)..]))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Argument '{arg}' contains a forbidden 'file:' URI scheme blocked by Gate 2.");
            }

            // Handle dotnet MSBuild response files (@file.rsp), property switches, colon/equals/separate path switches,
            // attached short options, and generic colon/equals switch payloads (including args forwarded after '--').
            if (isDotnet)
            {
                if (arg.Length > 1 && arg[0] == '@')
                {
                    var rspPath = arg[1..].Trim().Trim('"');
                    if (!string.IsNullOrEmpty(rspPath))
                    {
                        var rspRes = ValidateSinglePathCandidate(rspPath, arg, workspaceRootPath, canonicalRoot, workDirRelPrefix);
                        if (rspRes.IsFailure) return rspRes;
                    }

                    continue;
                }

                if (IsSeparateDotnetPropertyFlag(arg))
                {
                    if (i + 1 < args.Count)
                    {
                        var nextSpec = args[++i];
                        var propRes = ValidateDotnetPropertySpec(nextSpec, $"{arg} {nextSpec}", workspaceRootPath, canonicalRoot, effectiveWorkDir, workDirRelPrefix);
                        if (propRes.IsFailure) return propRes;
                    }

                    continue;
                }

                if (TryExtractDotnetPropertySpec(arg, out var propSpec))
                {
                    var propRes = ValidateDotnetPropertySpec(propSpec, arg, workspaceRootPath, canonicalRoot, effectiveWorkDir, workDirRelPrefix);
                    if (propRes.IsFailure) return propRes;
                    continue;
                }

                if (TryExtractDotnetColonPathSwitch(arg, out var switchPayload, out var isLoggerSwitch))
                {
                    var switchRes = ValidateDotnetColonSwitchPayload(switchPayload, arg, isLoggerSwitch, workspaceRootPath, canonicalRoot, effectiveWorkDir, workDirRelPrefix);
                    if (switchRes.IsFailure) return switchRes;
                    continue;
                }

                if (TryMatchSeparateDotnetPathSwitch(arg, out var isSeparateLoggerSwitch))
                {
                    if (i + 1 < args.Count && !args[i + 1].StartsWith('-') && !IsDotnetSlashSwitch(args[i + 1]))
                    {
                        var nextVal = args[++i];
                        var nextRes = ValidateDotnetColonSwitchPayload(nextVal, $"{arg} {nextVal}", isSeparateLoggerSwitch, workspaceRootPath, canonicalRoot, effectiveWorkDir, workDirRelPrefix);
                        if (nextRes.IsFailure) return nextRes;
                    }

                    continue;
                }

                if (TryExtractDotnetAttachedShortOption(arg, out var attachedTail, out var isAttachedLogger))
                {
                    var attachedRes = ValidateDotnetColonSwitchPayload(attachedTail, arg, isAttachedLogger, workspaceRootPath, canonicalRoot, effectiveWorkDir, workDirRelPrefix);
                    if (attachedRes.IsFailure) return attachedRes;
                    continue;
                }

                // Defense-in-depth catch-all: validate payload of ANY colon- or equals-delimited dotnet/MSBuild switch
                if ((arg[0] is '-' or '/') &&
                    TrySplitDotnetSwitch(arg, allowEquals: true, out var genericSwitchName, out var genericPayload) &&
                    (arg[0] == '-' || (!genericSwitchName.Contains('/') && !genericSwitchName.Contains('\\'))))
                {
                    var genericRes = ValidateDotnetColonSwitchPayload(
                        genericPayload,
                        arg,
                        splitCommas: false,
                        workspaceRootPath,
                        canonicalRoot,
                        effectiveWorkDir,
                        workDirRelPrefix);
                    if (genericRes.IsFailure) return genericRes;

                    if (arg[0] == '-' || IsDotnetSlashSwitch(arg))
                    {
                        continue;
                    }
                }
            }

            // Handle remaining MSBuild slash switches for dotnet (e.g. /v:minimal, /nologo)
            if (isDotnet && IsDotnetSlashSwitch(arg))
            {
                var eqIdx = arg.IndexOf('=');
                if (eqIdx > 0 && eqIdx + 1 < arg.Length)
                {
                    var rhs = arg[(eqIdx + 1)..].Trim().Trim('"');
                    if (IsForbiddenFileUri(rhs))
                    {
                        return Result.Failure(
                            HaspraErrorCodes.GuardrailBlocked,
                            2,
                            $"Argument '{arg}' contains a forbidden 'file:' URI scheme blocked by Gate 2.");
                    }

                    if (!string.IsNullOrEmpty(rhs) && LooksLikePathCandidate(rhs, effectiveWorkDir, isGit: false))
                    {
                        var rhsRes = ValidateSinglePathCandidate(rhs, arg, workspaceRootPath, canonicalRoot, workDirRelPrefix);
                        if (rhsRes.IsFailure) return rhsRes;
                    }
                }

                continue;
            }

            if (!afterDoubleDash && arg.StartsWith('-'))
            {
                var eqIdx = arg.IndexOf('=');
                if (eqIdx > 0 && eqIdx + 1 < arg.Length)
                {
                    var rhs = arg[(eqIdx + 1)..].Trim().Trim('"');
                    if (IsForbiddenFileUri(rhs))
                    {
                        return Result.Failure(
                            HaspraErrorCodes.GuardrailBlocked,
                            2,
                            $"Argument '{arg}' contains a forbidden 'file:' URI scheme blocked by Gate 2.");
                    }

                    if (!string.IsNullOrEmpty(rhs) && LooksLikePathCandidate(rhs, effectiveWorkDir, isGit))
                    {
                        var rhsRes = ValidateSinglePathCandidate(rhs, arg, workspaceRootPath, canonicalRoot, workDirRelPrefix);
                        if (rhsRes.IsFailure) return rhsRes;
                    }
                }

                continue;
            }

            // Positional argument (or argument after --)
            if (isGit && arg.Contains(':') && !HasWindowsDrivePrefix(arg))
            {
                // Git revspec like HEAD:src/file.cs -> validate path portion after ':'
                var colonIdx = arg.LastIndexOf(':');
                var revPath = colonIdx >= 0 && colonIdx + 1 < arg.Length ? StripGitPathspecMagic(arg[(colonIdx + 1)..]) : string.Empty;
                if (!string.IsNullOrWhiteSpace(revPath) && LooksLikePathCandidate(revPath, effectiveWorkDir, isGit: true))
                {
                    var revRes = ValidateSinglePathCandidate(revPath, arg, workspaceRootPath, canonicalRoot, workDirRelPrefix);
                    if (revRes.IsFailure) return revRes;
                }

                continue;
            }

            var positionalEqIdx = arg.IndexOf('=');
            if (positionalEqIdx > 0 && positionalEqIdx + 1 < arg.Length)
            {
                var rhs = arg[(positionalEqIdx + 1)..].Trim().Trim('"');
                if (IsForbiddenFileUri(rhs))
                {
                    return Result.Failure(
                        HaspraErrorCodes.GuardrailBlocked,
                        2,
                        $"Argument '{arg}' contains a forbidden 'file:' URI scheme blocked by Gate 2.");
                }

                if (!string.IsNullOrEmpty(rhs) && LooksLikePathCandidate(rhs, effectiveWorkDir, isGit))
                {
                    var rhsRes = ValidateSinglePathCandidate(rhs, arg, workspaceRootPath, canonicalRoot, workDirRelPrefix);
                    if (rhsRes.IsFailure) return rhsRes;
                }
            }

            if (LooksLikePathCandidate(arg, effectiveWorkDir, isGit))
            {
                var res = ValidateSinglePathCandidate(arg, arg, workspaceRootPath, canonicalRoot, workDirRelPrefix);
                if (res.IsFailure) return res;
            }
        }

        return Result.Success();
    }

    private bool LooksLikePathCandidate(string value, string effectiveWorkDir, bool isGit)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (IsUncOrDevicePrefix(value) || HasWindowsDrivePrefix(value) || value.StartsWith('/'))
        {
            return true;
        }

        if (HasDotDotSegment(value))
        {
            return true;
        }

        if (pathGuard.IsSecretPath(value))
        {
            return true;
        }

        if (value.Contains('/') || value.Contains('\\'))
        {
            // Ignore git ref ranges like origin/main..HEAD when no '..' path segment is present
            if (isGit && value.Contains("..", StringComparison.Ordinal) && !HasDotDotSegment(value))
            {
                return false;
            }

            return true;
        }

        // Check if it matches an existing file/directory in working directory (e.g. "node script.js" or symlink)
        try
        {
            if (value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
            {
                var combined = Path.Combine(effectiveWorkDir, value);
                if (File.Exists(combined) || Directory.Exists(combined))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignore invalid path probes for non-path tokens
        }

        return false;
    }

    private Result ValidateSinglePathCandidate(
        string candidate,
        string originalArg,
        string workspaceRootPath,
        string canonicalRoot,
        string workDirRelPrefix)
    {
        if (IsUncOrDevicePrefix(candidate))
        {
            return Result.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                $"Argument '{originalArg}' contains a forbidden UNC or device path.");
        }

        if (HasDotDotSegment(candidate))
        {
            return Result.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                $"Argument '{originalArg}' contains path traversal '..' blocked by Gate 2.");
        }

        if (HasWindowsDrivePrefix(candidate) || Path.IsPathRooted(candidate))
        {
            if (!OperatingSystem.IsWindows() && HasWindowsDrivePrefix(candidate))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Argument '{originalArg}' points outside the workspace root.");
            }

            string fullAbs;
            try
            {
                fullAbs = Path.GetFullPath(candidate);
            }
            catch
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Argument '{originalArg}' is not a valid path within the workspace.");
            }

            var relFromRoot = Path.GetRelativePath(canonicalRoot, fullAbs).Replace('\\', '/');
            if (relFromRoot == ".." ||
                relFromRoot.StartsWith("../", StringComparison.Ordinal) ||
                Path.IsPathRooted(relFromRoot))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Argument '{originalArg}' escapes workspace root '{workspaceRootPath}'.");
            }

            if (relFromRoot == ".")
            {
                return Result.Success();
            }

            var absGuard = pathGuard.ResolveAndValidatePath(workspaceRootPath, relFromRoot, allowNonExistentTarget: true);
            if (!absGuard.IsAllowed)
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Argument '{originalArg}' rejected by Gate 2 path/secret guard ({absGuard.Error?.ErrorCode}): {absGuard.Error?.Message}");
            }

            return Result.Success();
        }

        var normalizedRel = candidate.Replace('\\', '/').TrimStart('/');
        var relPath = string.IsNullOrEmpty(workDirRelPrefix)
            ? normalizedRel
            : $"{workDirRelPrefix}/{normalizedRel}";

        var guardRes = pathGuard.ResolveAndValidatePath(workspaceRootPath, relPath, allowNonExistentTarget: true);
        if (!guardRes.IsAllowed)
        {
            return Result.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                $"Argument '{originalArg}' rejected by Gate 2 path/secret guard ({guardRes.Error?.ErrorCode}): {guardRes.Error?.Message}");
        }

        return Result.Success();
    }

    private Result ValidateDotnetPropertySpec(
        string propertySpec,
        string originalArg,
        string workspaceRootPath,
        string canonicalRoot,
        string effectiveWorkDir,
        string workDirRelPrefix)
    {
        foreach (var rawPart in propertySpec.Split([';', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            var part = rawPart.Trim();
            if (string.IsNullOrEmpty(part)) continue;

            var eqIdx = part.IndexOf('=');
            var candidate = eqIdx > 0 && eqIdx + 1 < part.Length
                ? part[(eqIdx + 1)..].Trim().Trim('"')
                : part.Trim('"');

            if (IsForbiddenFileUri(candidate))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Argument '{originalArg}' contains a forbidden 'file:' URI scheme blocked by Gate 2.");
            }

            if (!string.IsNullOrEmpty(candidate) && LooksLikePathCandidate(candidate, effectiveWorkDir, isGit: false))
            {
                var res = ValidateSinglePathCandidate(candidate, originalArg, workspaceRootPath, canonicalRoot, workDirRelPrefix);
                if (res.IsFailure) return res;
            }
        }

        return Result.Success();
    }

    private Result ValidateDotnetColonSwitchPayload(
        string payload,
        string originalArg,
        bool splitCommas,
        string workspaceRootPath,
        string canonicalRoot,
        string effectiveWorkDir,
        string workDirRelPrefix)
    {
        foreach (var rawPart in payload.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var part = rawPart.Trim();
            if (string.IsNullOrEmpty(part)) continue;

            if (splitCommas)
            {
                foreach (var subRaw in part.Split([',', '*'], StringSplitOptions.RemoveEmptyEntries))
                {
                    var subRes = ValidateDotnetPayloadToken(subRaw, originalArg, workspaceRootPath, canonicalRoot, effectiveWorkDir, workDirRelPrefix);
                    if (subRes.IsFailure) return subRes;
                }

                continue;
            }

            var partRes = ValidateDotnetPayloadToken(part, originalArg, workspaceRootPath, canonicalRoot, effectiveWorkDir, workDirRelPrefix);
            if (partRes.IsFailure) return partRes;
        }

        return Result.Success();
    }

    private Result ValidateDotnetPayloadToken(
        string rawToken,
        string originalArg,
        string workspaceRootPath,
        string canonicalRoot,
        string effectiveWorkDir,
        string workDirRelPrefix)
    {
        var token = rawToken.Trim();
        if (string.IsNullOrEmpty(token))
        {
            return Result.Success();
        }

        var eqIdx = token.IndexOf('=');
        if (eqIdx > 0 && eqIdx + 1 < token.Length)
        {
            var lhs = token[..eqIdx].Trim().Trim('"');
            var rhs = token[(eqIdx + 1)..].Trim().Trim('"');

            if (IsForbiddenFileUri(rhs) || IsForbiddenFileUri(lhs))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Argument '{originalArg}' contains a forbidden 'file:' URI scheme blocked by Gate 2.");
            }

            if (!string.IsNullOrEmpty(rhs) && LooksLikePathCandidate(rhs, effectiveWorkDir, isGit: false))
            {
                var rhsRes = ValidateSinglePathCandidate(rhs, originalArg, workspaceRootPath, canonicalRoot, workDirRelPrefix);
                if (rhsRes.IsFailure) return rhsRes;
            }

            // Also catch bare paths containing '=' (e.g. /bl:/tmp/a=b.binlog or /bl:../a=b.binlog)
            if (!string.IsNullOrEmpty(lhs) && LooksLikePathCandidate(lhs, effectiveWorkDir, isGit: false))
            {
                var fullCand = token.Trim('"');
                var lhsRes = ValidateSinglePathCandidate(fullCand, originalArg, workspaceRootPath, canonicalRoot, workDirRelPrefix);
                if (lhsRes.IsFailure) return lhsRes;
            }

            return Result.Success();
        }

        var bareCand = token.Trim('"');
        if (IsForbiddenFileUri(bareCand))
        {
            return Result.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                $"Argument '{originalArg}' contains a forbidden 'file:' URI scheme blocked by Gate 2.");
        }

        if (!string.IsNullOrEmpty(bareCand) && LooksLikePathCandidate(bareCand, effectiveWorkDir, isGit: false))
        {
            return ValidateSinglePathCandidate(bareCand, originalArg, workspaceRootPath, canonicalRoot, workDirRelPrefix);
        }

        return Result.Success();
    }

    private static bool TrySplitDotnetSwitch(string arg, bool allowEquals, out ReadOnlySpan<char> name, out string payload)
    {
        name = default;
        payload = string.Empty;

        if (arg.Length < 3)
        {
            return false;
        }

        ReadOnlySpan<char> body;
        if (arg.StartsWith("--", StringComparison.Ordinal))
        {
            body = arg.AsSpan(2);
        }
        else if (arg[0] is '/' or '-')
        {
            body = arg.AsSpan(1);
        }
        else
        {
            return false;
        }

        var colonIdx = body.IndexOf(':');
        var eqIdx = allowEquals ? body.IndexOf('=') : -1;
        var sepIdx = colonIdx >= 0 && eqIdx >= 0 ? Math.Min(colonIdx, eqIdx) : Math.Max(colonIdx, eqIdx);
        if (sepIdx <= 0 || sepIdx + 1 >= body.Length)
        {
            return false;
        }

        name = body[..sepIdx];
        payload = body[(sepIdx + 1)..].ToString();
        return true;
    }

    private static bool TryExtractDotnetColonPathSwitch(string arg, out string payload, out bool isLoggerSwitch)
    {
        payload = string.Empty;
        isLoggerSwitch = false;

        if (!TrySplitDotnetSwitch(arg, allowEquals: true, out var name, out var extracted))
        {
            return false;
        }

        if (MatchesSwitchName(name, "l") ||
            MatchesSwitchName(name, "logger") ||
            MatchesSwitchName(name, "dl") ||
            MatchesSwitchName(name, "distributedLogger"))
        {
            payload = extracted;
            isLoggerSwitch = true;
            return true;
        }

        if (MatchesSwitchName(name, "bl") ||
            MatchesSwitchName(name, "binaryLogger") ||
            MatchesSwitchName(name, "binarylog") ||
            MatchesSwitchName(name, "flp", allowDigitSuffix: true) ||
            MatchesSwitchName(name, "fileLoggerParameters", allowDigitSuffix: true) ||
            MatchesSwitchName(name, "fl", allowDigitSuffix: true) ||
            MatchesSwitchName(name, "fileLogger", allowDigitSuffix: true) ||
            MatchesSwitchName(name, "o") ||
            MatchesSwitchName(name, "output") ||
            MatchesSwitchName(name, "artifacts-path") ||
            MatchesSwitchName(name, "results-directory") ||
            MatchesSwitchName(name, "diag") ||
            MatchesSwitchName(name, "d") ||
            MatchesSwitchName(name, "pp") ||
            MatchesSwitchName(name, "preprocess") ||
            MatchesSwitchName(name, "getResultOutputFile") ||
            MatchesSwitchName(name, "report") ||
            MatchesSwitchName(name, "packages") ||
            MatchesSwitchName(name, "lock-file-path") ||
            MatchesSwitchName(name, "source") ||
            MatchesSwitchName(name, "manifest") ||
            MatchesSwitchName(name, "include") ||
            MatchesSwitchName(name, "exclude") ||
            MatchesSwitchName(name, "r") ||
            MatchesSwitchName(name, "ts") ||
            MatchesSwitchName(name, "targets") ||
            MatchesSwitchName(name, "profileEvaluation") ||
            MatchesSwitchName(name, "irc") ||
            MatchesSwitchName(name, "inputResultsCaches") ||
            MatchesSwitchName(name, "orc") ||
            MatchesSwitchName(name, "outputResultsCache"))
        {
            payload = extracted;
            return true;
        }

        return false;
    }

    private static bool TryExtractDotnetAttachedShortOption(string arg, out string tail, out bool isLoggerSwitch)
    {
        tail = string.Empty;
        isLoggerSwitch = false;

        if (arg.Length <= 2 || arg[0] != '-' || arg[1] == '-')
        {
            return false;
        }

        var first = char.ToLowerInvariant(arg[1]);
        if (first is not ('d' or 'o' or 'l' or 's' or 'r'))
        {
            return false;
        }

        var body = arg[1..];
        if (KnownDotnetSingleDashMultiLetterSwitches.Contains(body))
        {
            return false;
        }

        if (TrySplitDotnetSwitch(arg, allowEquals: true, out var splitName, out _) &&
            KnownDotnetSingleDashMultiLetterSwitches.Contains(splitName.ToString()))
        {
            return false;
        }

        tail = arg[2..];
        isLoggerSwitch = first == 'l';
        return true;
    }

    private static bool TryMatchSeparateDotnetPathSwitch(string arg, out bool isLoggerSwitch)
    {
        isLoggerSwitch = false;
        if (arg.Length < 2)
        {
            return false;
        }

        ReadOnlySpan<char> name;
        if (arg.StartsWith("--", StringComparison.Ordinal))
        {
            name = arg.AsSpan(2);
        }
        else if (arg[0] is '/' or '-')
        {
            name = arg.AsSpan(1);
        }
        else
        {
            return false;
        }

        if (name.IndexOfAny(':', '=') >= 0)
        {
            return false;
        }

        if (MatchesSwitchName(name, "l") ||
            MatchesSwitchName(name, "logger") ||
            MatchesSwitchName(name, "dl") ||
            MatchesSwitchName(name, "distributedLogger"))
        {
            isLoggerSwitch = true;
            return true;
        }

        return MatchesSwitchName(name, "bl") ||
               MatchesSwitchName(name, "binaryLogger") ||
               MatchesSwitchName(name, "binarylog") ||
               MatchesSwitchName(name, "flp", allowDigitSuffix: true) ||
               MatchesSwitchName(name, "fileLoggerParameters", allowDigitSuffix: true) ||
               MatchesSwitchName(name, "o") ||
               MatchesSwitchName(name, "output") ||
               MatchesSwitchName(name, "artifacts-path") ||
               MatchesSwitchName(name, "results-directory") ||
               MatchesSwitchName(name, "diag") ||
               MatchesSwitchName(name, "d") ||
               MatchesSwitchName(name, "pp") ||
               MatchesSwitchName(name, "preprocess") ||
               MatchesSwitchName(name, "getResultOutputFile") ||
               MatchesSwitchName(name, "report") ||
               MatchesSwitchName(name, "packages") ||
               MatchesSwitchName(name, "lock-file-path") ||
               MatchesSwitchName(name, "source") ||
               MatchesSwitchName(name, "manifest") ||
               MatchesSwitchName(name, "include") ||
               MatchesSwitchName(name, "exclude") ||
               MatchesSwitchName(name, "r") ||
               MatchesSwitchName(name, "ts") ||
               MatchesSwitchName(name, "targets") ||
               MatchesSwitchName(name, "profileEvaluation") ||
               MatchesSwitchName(name, "irc") ||
               MatchesSwitchName(name, "inputResultsCaches") ||
               MatchesSwitchName(name, "orc") ||
               MatchesSwitchName(name, "outputResultsCache");
    }

    private static bool IsDotnetSlashSwitch(string arg)
    {
        if (arg.Length < 2 || arg[0] != '/')
        {
            return false;
        }

        var body = arg.AsSpan(1);
        var colonIdx = body.IndexOf(':');
        var eqIdx = body.IndexOf('=');
        var sepIdx = colonIdx >= 0 && eqIdx >= 0 ? Math.Min(colonIdx, eqIdx) : Math.Max(colonIdx, eqIdx);
        var hasSep = sepIdx >= 0;
        var name = hasSep ? body[..sepIdx] : body;

        if (MatchesSwitchName(name, "p") ||
            MatchesSwitchName(name, "property") ||
            MatchesSwitchName(name, "rp") ||
            MatchesSwitchName(name, "restoreProperty") ||
            MatchesSwitchName(name, "t") ||
            MatchesSwitchName(name, "target") ||
            MatchesSwitchName(name, "m") ||
            MatchesSwitchName(name, "maxcpucount") ||
            MatchesSwitchName(name, "bl") ||
            MatchesSwitchName(name, "binaryLogger") ||
            MatchesSwitchName(name, "binarylog") ||
            MatchesSwitchName(name, "fl", allowDigitSuffix: true) ||
            MatchesSwitchName(name, "fileLogger", allowDigitSuffix: true) ||
            MatchesSwitchName(name, "flp", allowDigitSuffix: true) ||
            MatchesSwitchName(name, "fileLoggerParameters", allowDigitSuffix: true) ||
            MatchesSwitchName(name, "logger") ||
            MatchesSwitchName(name, "dl") ||
            MatchesSwitchName(name, "distributedLogger") ||
            MatchesSwitchName(name, "dfl") ||
            MatchesSwitchName(name, "distributedFileLogger") ||
            MatchesSwitchName(name, "pp") ||
            MatchesSwitchName(name, "preprocess") ||
            MatchesSwitchName(name, "artifacts-path") ||
            MatchesSwitchName(name, "results-directory") ||
            MatchesSwitchName(name, "diag") ||
            MatchesSwitchName(name, "report") ||
            MatchesSwitchName(name, "packages") ||
            MatchesSwitchName(name, "lock-file-path") ||
            MatchesSwitchName(name, "source") ||
            MatchesSwitchName(name, "manifest") ||
            MatchesSwitchName(name, "include") ||
            MatchesSwitchName(name, "exclude") ||
            MatchesSwitchName(name, "ts") ||
            MatchesSwitchName(name, "targets") ||
            MatchesSwitchName(name, "profileEvaluation") ||
            MatchesSwitchName(name, "irc") ||
            MatchesSwitchName(name, "inputResultsCaches") ||
            MatchesSwitchName(name, "orc") ||
            MatchesSwitchName(name, "outputResultsCache") ||
            MatchesSwitchName(name, "getResultOutputFile"))
        {
            return true;
        }

        if (hasSep &&
            (MatchesSwitchName(name, "v") ||
             MatchesSwitchName(name, "verbosity") ||
             MatchesSwitchName(name, "l") ||
             MatchesSwitchName(name, "o") ||
             MatchesSwitchName(name, "output") ||
             MatchesSwitchName(name, "d") ||
             MatchesSwitchName(name, "r")))
        {
            return true;
        }

        return !hasSep &&
               (MatchesSwitchName(name, "nologo") ||
                MatchesSwitchName(name, "restore") ||
                MatchesSwitchName(name, "noRestore"));
    }

    private static bool MatchesSwitchName(ReadOnlySpan<char> name, string expected, bool allowDigitSuffix = false)
    {
        if (name.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!allowDigitSuffix ||
            name.Length <= expected.Length ||
            !name[..expected.Length].Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var ch in name[expected.Length..])
        {
            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsForbiddenFileUri(string value)
    {
        var trimmed = value.Trim().Trim('"', '\'');
        return trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUncOrDevicePrefix(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal) ||
        path.StartsWith("//", StringComparison.Ordinal) ||
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
        path.StartsWith(@"\\.\", StringComparison.Ordinal);

    private static bool HasWindowsDrivePrefix(string path) =>
        path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':';

    private static bool HasDotDotSegment(string path)
    {
        foreach (var seg in path.Split(['/', '\\'], StringSplitOptions.None))
        {
            if (seg == "..")
            {
                return true;
            }
        }

        return false;
    }

    internal const int MaxGuardrailStreamBytes = 64 * 1024;

    internal static async Task<(string Text, bool Truncated)> ReadBoundedStreamAsync(
        TextReader reader,
        int maxBytes,
        CancellationToken ct)
    {
        if (maxBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        var sb = new StringBuilder();
        var buffer = new char[4096];
        var pendingHigh = 0; // 0 or 1; when 1, buffer[0] holds a trailing high surrogate carried across chunks
        var usedBytes = 0;
        var truncated = false;

        while (true)
        {
            var read = await reader.ReadAsync(
                buffer.AsMemory(pendingHigh, buffer.Length - pendingHigh),
                ct).ConfigureAwait(false);
            if (read == 0)
            {
                if (pendingHigh == 1)
                {
                    // Stream genuinely ended with a lone unpaired high surrogate; emit U+FFFD if budget allows.
                    AppendChunkBounded(sb, "\uFFFD".AsSpan(), maxBytes, ref usedBytes, ref truncated);
                }

                break;
            }

            var totalChars = pendingHigh + read;
            pendingHigh = 0;

            if (usedBytes >= maxBytes)
            {
                truncated = true;
                continue;
            }

            var processLen = totalChars;
            if (char.IsHighSurrogate(buffer[totalChars - 1]))
            {
                processLen = totalChars - 1;
                pendingHigh = 1;
            }

            if (processLen > 0)
            {
                AppendChunkBounded(sb, buffer.AsSpan(0, processLen), maxBytes, ref usedBytes, ref truncated);
            }

            if (pendingHigh == 1)
            {
                if (usedBytes >= maxBytes)
                {
                    truncated = true;
                    pendingHigh = 0;
                }
                else
                {
                    buffer[0] = buffer[totalChars - 1];
                }
            }
        }

        return (sb.ToString(), truncated);
    }

    private static void AppendChunkBounded(
        StringBuilder sb,
        ReadOnlySpan<char> chunk,
        int maxBytes,
        ref int usedBytes,
        ref bool truncated)
    {
        if (chunk.IsEmpty)
        {
            return;
        }

        if (usedBytes >= maxBytes)
        {
            truncated = true;
            return;
        }

        var chunkBytes = Encoding.UTF8.GetByteCount(chunk);
        var remaining = maxBytes - usedBytes;
        if (chunkBytes <= remaining)
        {
            sb.Append(chunk);
            usedBytes += chunkBytes;
            return;
        }

        truncated = true;
        var takeChars = 0;
        var takenBytes = 0;
        while (takeChars < chunk.Length)
        {
            var charLen = char.IsHighSurrogate(chunk[takeChars]) &&
                          takeChars + 1 < chunk.Length &&
                          char.IsLowSurrogate(chunk[takeChars + 1])
                ? 2
                : 1;
            var nextBytes = Encoding.UTF8.GetByteCount(chunk.Slice(takeChars, charLen));
            if (takenBytes + nextBytes > remaining)
            {
                break;
            }

            takenBytes += nextBytes;
            takeChars += charLen;
        }

        if (takeChars > 0)
        {
            sb.Append(chunk[..takeChars]);
        }

        usedBytes = maxBytes;
    }

    private async Task<Result> InvokeSdlcGuardrailsScriptAsync(
        string scriptPath,
        string workingDirectory,
        string commandLine,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = NodeExecutable,
            WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory : Path.GetDirectoryName(scriptPath)!,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        SanitizeEnvironment(psi);
        psi.Environment["SDLC_GUARDRAIL_FAIL_CLOSED"] = "1";
        psi.ArgumentList.Add(scriptPath);

        Process? proc = null;
        CancellationTokenSource? timeoutCts = null;
        Task<(string Text, bool Truncated)>? stdoutTask = null;
        Task<(string Text, bool Truncated)>? stderrTask = null;
        try
        {
            proc = Process.Start(psi);
            if (proc is null)
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailUnavailable,
                    2,
                    "Fail-closed: failed to launch node runtime for sdlc-guardrails.mjs.");
            }

            var payloadJson = JsonSerializer.Serialize(new
            {
                cwd = workingDirectory,
                tool_input = new
                {
                    CommandLine = commandLine
                }
            });

            timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeoutMilliseconds);

            stdoutTask = ReadBoundedStreamAsync(proc.StandardOutput, MaxGuardrailStreamBytes, timeoutCts.Token);
            stderrTask = ReadBoundedStreamAsync(proc.StandardError, MaxGuardrailStreamBytes, timeoutCts.Token);

            try
            {
                await proc.StandardInput.WriteAsync(payloadJson.AsMemory(), timeoutCts.Token).ConfigureAwait(false);
                await proc.StandardInput.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
                proc.StandardInput.Close();
            }
            catch (IOException) when (!timeoutCts.IsCancellationRequested)
            {
                // Child script exited before consuming stdin (EPIPE / broken pipe on Linux/macOS);
                // proceed to WaitForExitAsync and stdout/stderr parsing.
                try { proc.StandardInput.Close(); } catch { }
            }

            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            var (rawStdout, stdoutTruncated) = await stdoutTask.ConfigureAwait(false);
            var (rawStderr, stderrTruncated) = await stderrTask.ConfigureAwait(false);
            var stdout = rawStdout.Trim();
            var stderr = rawStderr.Trim();

            if (proc.ExitCode != 0)
            {
                var safeStderr = _outputRedactor.Redact(stderr);
                if (stderrTruncated)
                {
                    safeStderr = string.IsNullOrEmpty(safeStderr)
                        ? "[truncated at 64 KiB]"
                        : $"{safeStderr} [truncated at 64 KiB]";
                }

                logger.LogWarning("sdlc-guardrails.mjs exited with non-zero code {ExitCode}. Stderr: {Stderr}",
                    proc.ExitCode, safeStderr);
                return Result.Failure(
                    HaspraErrorCodes.GuardrailUnavailable,
                    2,
                    $"Fail-closed: sdlc-guardrails.mjs exited with code {proc.ExitCode}.");
            }

            if (stdoutTruncated)
            {
                logger.LogWarning(
                    "sdlc-guardrails.mjs stdout exceeded {MaxBytes}-byte safety cap; failing closed.",
                    MaxGuardrailStreamBytes);
                return Result.Failure(
                    HaspraErrorCodes.GuardrailUnavailable,
                    2,
                    $"Fail-closed: sdlc-guardrails.mjs stdout exceeded {MaxGuardrailStreamBytes}-byte safety cap.");
            }

            if (string.IsNullOrWhiteSpace(stdout))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailUnavailable,
                    2,
                    "Fail-closed: sdlc-guardrails.mjs returned empty stdout.");
            }

            return ParseGuardrailStdoutJson(stdout);
        }
        catch (OperationCanceledException)
        {
            await CleanupProcessAndStreamsAsync(proc, timeoutCts, stdoutTask, stderrTask).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            return Result.Failure(
                HaspraErrorCodes.GuardrailUnavailable,
                2,
                $"Fail-closed: sdlc-guardrails.mjs timed out after {TimeoutMilliseconds}ms.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await CleanupProcessAndStreamsAsync(proc, timeoutCts, stdoutTask, stderrTask).ConfigureAwait(false);
            var baseEx = ex.GetBaseException();
            var safeMessage = _outputRedactor.Redact(baseEx.Message);
            logger.LogWarning(
                "sdlc-guardrails.mjs execution error ({ExceptionType}): {SafeMessage}",
                baseEx.GetType().Name,
                safeMessage);
            return Result.Failure(
                HaspraErrorCodes.GuardrailUnavailable,
                2,
                $"Fail-closed: sdlc-guardrails.mjs execution failed: {safeMessage}");
        }
        finally
        {
            if (stdoutTask is { IsCompleted: false } || stderrTask is { IsCompleted: false })
            {
                await CleanupProcessAndStreamsAsync(proc, timeoutCts, stdoutTask, stderrTask).ConfigureAwait(false);
            }

            timeoutCts?.Dispose();
            proc?.Dispose();
        }
    }

    private static async Task CleanupProcessAndStreamsAsync(
        Process? proc,
        CancellationTokenSource? timeoutCts,
        Task<(string Text, bool Truncated)>? stdoutTask,
        Task<(string Text, bool Truncated)>? stderrTask)
    {
        try
        {
            timeoutCts?.Cancel();
        }
        catch
        {
        }

        TryKillTree(proc);

        if (stdoutTask is not null && stderrTask is not null)
        {
            try
            {
                await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch
            {
                ObserveFaultIfPending(stdoutTask);
                ObserveFaultIfPending(stderrTask);
            }
        }
        else if (stdoutTask is not null)
        {
            try
            {
                await stdoutTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch
            {
                ObserveFaultIfPending(stdoutTask);
            }
        }
        else if (stderrTask is not null)
        {
            try
            {
                await stderrTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch
            {
                ObserveFaultIfPending(stderrTask);
            }
        }
    }

    private static void ObserveFaultIfPending(Task task)
    {
        if (task.IsFaulted)
        {
            _ = task.Exception;
        }
        else if (!task.IsCompleted)
        {
            _ = task.ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private static Result ParseGuardrailStdoutJson(string stdout)
    {
        // Support single-line JSON (or take the last non-empty JSON line if needed)
        var candidateLine = stdout;
        if (stdout.Contains('\n'))
        {
            var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length != 1)
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailUnavailable,
                    2,
                    "Fail-closed: sdlc-guardrails.mjs must return a single JSON line.");
            }

            candidateLine = lines[0];
        }

        try
        {
            using var doc = JsonDocument.Parse(candidateLine);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("decision", out var decisionProp) ||
                decisionProp.ValueKind != JsonValueKind.String)
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailUnavailable,
                    2,
                    "Fail-closed: sdlc-guardrails.mjs JSON missing string 'decision' property.");
            }

            var decision = decisionProp.GetString();
            if (string.Equals(decision, "allow", StringComparison.Ordinal))
            {
                return Result.Success();
            }

            if (string.Equals(decision, "deny", StringComparison.Ordinal))
            {
                var reason = doc.RootElement.TryGetProperty("reason", out var reasonProp) &&
                             reasonProp.ValueKind == JsonValueKind.String
                    ? reasonProp.GetString()
                    : "Blocked by sdlc-guardrails.mjs.";
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    string.IsNullOrWhiteSpace(reason) ? "Blocked by sdlc-guardrails.mjs." : reason!);
            }

            return Result.Failure(
                HaspraErrorCodes.GuardrailUnavailable,
                2,
                $"Fail-closed: sdlc-guardrails.mjs returned unknown decision '{decision}'.");
        }
        catch (JsonException)
        {
            return Result.Failure(
                HaspraErrorCodes.GuardrailUnavailable,
                2,
                "Fail-closed: sdlc-guardrails.mjs returned malformed JSON.");
        }
    }

    private static void SanitizeEnvironment(ProcessStartInfo psi)
    {
        var keys = psi.Environment.Keys.ToList();
        foreach (var key in keys)
        {
            if (SensitiveEnvExactKeys.Contains(key) ||
                SensitiveEnvPrefixes.Any(p => key.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            {
                psi.Environment.Remove(key);
            }
        }
    }

    private static void TryKillTree(Process? proc)
    {
        if (proc is null) return;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
    }

    private static string FormatCommandLine(string executable, IReadOnlyList<string> args)
    {
        if (args.Count == 0) return executable;
        var sb = new StringBuilder(executable);
        foreach (var arg in args)
        {
            sb.Append(' ');
            if (arg.Length == 0 || arg.Any(c => char.IsWhiteSpace(c) || c == '"'))
            {
                sb.Append('"').Append(arg.Replace("\"", "\\\"")).Append('"');
            }
            else
            {
                sb.Append(arg);
            }
        }

        return sb.ToString();
    }
}
