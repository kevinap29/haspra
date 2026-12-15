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
    ILogger<SdlcGuardrailBridge> logger) : ISdlcGuardrailBridge
{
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
        "diff",
        "log",
        "branch",
        "rev-parse",
        "show"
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

    private static readonly HashSet<string> AllowedVerifyGateFlags = new(StringComparer.Ordinal)
    {
        "--skip-security",
        "--strict"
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

    public string GuardrailStatus =>
        string.IsNullOrWhiteSpace(options.Value.SdlcBundlePath) ? "SilentSkip" : "Linked";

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

        if (hasPreset)
        {
            var presetRes = ResolvePresetCommand(spec, rulesChecked);
            if (presetRes.IsFailure)
            {
                return Result<GuardrailEvaluationResult>.Failure(presetRes.Error!);
            }

            (resolvedExe, resolvedArgs) = presetRes.Value;
        }
        else
        {
            var staticRes = ValidateStaticExecutableCommand(spec.Executable!, spec.Arguments ?? [], rulesChecked);
            if (staticRes.IsFailure)
            {
                return Result<GuardrailEvaluationResult>.Failure(staticRes.Error!);
            }

            (resolvedExe, resolvedArgs) = staticRes.Value;
        }

        var commandLine = FormatCommandLine(resolvedExe, resolvedArgs);
        var bundlePath = options.Value.SdlcBundlePath;

        if (string.IsNullOrWhiteSpace(bundlePath))
        {
            return Result<GuardrailEvaluationResult>.Success(new GuardrailEvaluationResult(
                ResolvedExecutable: resolvedExe,
                ResolvedArguments: resolvedArgs,
                CommandLineSummary: commandLine,
                RulesChecked: rulesChecked,
                UsedSdlcScript: false));
        }

        var guardrailScriptPath = ResolveDualLayoutScriptPath(bundlePath, "hooks", "sdlc-guardrails.mjs");
        if (guardrailScriptPath is null)
        {
            return Result<GuardrailEvaluationResult>.Failure(
                HaspraErrorCodes.GuardrailUnavailable,
                2,
                $"Fail-closed: SdlcBundlePath is configured ('{bundlePath}') but hooks/sdlc-guardrails.mjs could not be found in installed or monorepo layout.");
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
            UsedSdlcScript: true));
    }

    public static string? ResolveDualLayoutScriptPath(string bundleRoot, string subdir, string fileName)
    {
        if (string.IsNullOrWhiteSpace(bundleRoot))
        {
            return null;
        }

        var fullRoot = Path.GetFullPath(bundleRoot);

        // Layout 1: Installed plugin layout (<root>/hooks/sdlc-guardrails.mjs or <root>/scripts/verify-gate.mjs)
        var installedCandidate = Path.Combine(fullRoot, subdir, fileName);
        if (File.Exists(installedCandidate))
        {
            return installedCandidate;
        }

        // Layout 2: Monorepo source layout (<root>/plugins/antigravity-sdlc/hooks/sdlc-guardrails.mjs)
        var monorepoCandidate = Path.Combine(fullRoot, "plugins", "antigravity-sdlc", subdir, fileName);
        if (File.Exists(monorepoCandidate))
        {
            return monorepoCandidate;
        }

        return null;
    }

    private Result<(string Executable, List<string> Arguments)> ResolvePresetCommand(
        GuardrailCommandSpec spec,
        List<string> rulesChecked)
    {
        var preset = spec.Preset!.Trim();
        if (!string.Equals(preset, "verify_gate", StringComparison.Ordinal))
        {
            return Result<(string, List<string>)>.Failure(
                HaspraErrorCodes.ValidationFailed,
                1,
                $"Unsupported preset '{preset}'. Only 'verify_gate' is supported.");
        }

        var bundlePath = options.Value.SdlcBundlePath;
        if (string.IsNullOrWhiteSpace(bundlePath))
        {
            return Result<(string, List<string>)>.Failure(
                HaspraErrorCodes.GuardrailUnavailable,
                2,
                "Preset 'verify_gate' requires SdlcBundlePath to be configured.");
        }

        var verifyScript = ResolveDualLayoutScriptPath(bundlePath, "scripts", "verify-gate.mjs");
        if (verifyScript is null)
        {
            return Result<(string, List<string>)>.Failure(
                HaspraErrorCodes.GuardrailUnavailable,
                2,
                $"Preset 'verify_gate' script (scripts/verify-gate.mjs) was not found under SdlcBundlePath '{bundlePath}'.");
        }

        var args = new List<string> { verifyScript, "--target-dir", spec.WorkspaceRootPath };
        if (spec.PresetFlags is not null)
        {
            foreach (var flag in spec.PresetFlags)
            {
                if (!AllowedVerifyGateFlags.Contains(flag))
                {
                    return Result<(string, List<string>)>.Failure(
                        HaspraErrorCodes.GuardrailBlocked,
                        2,
                        $"Forbidden presetFlag '{flag}' for verify_gate. Allowed: --skip-security, --strict.");
                }

                if (!args.Contains(flag, StringComparer.Ordinal))
                {
                    args.Add(flag);
                }
            }
        }

        rulesChecked.Add("preset:verify_gate");
        return Result<(string, List<string>)>.Success((NodeExecutable, args));
    }

    private static Result<(string Executable, List<string> Arguments)> ValidateStaticExecutableCommand(
        string rawExecutable,
        IReadOnlyList<string> rawArguments,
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

        rulesChecked.Add($"policy:{normalizedExe}");
        return Result<(string, List<string>)>.Success((normalizedExe, args));
    }

    private static Result ValidateGitReadOnlyArgs(IReadOnlyList<string> args)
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
                $"Git subcommand '{subcommand ?? "(none)"}' is blocked. Allowed read-only subcommands: status, diff, log, branch, rev-parse, show.");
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

        return Result.Success();
    }

    private static bool IsForbiddenGitFlag(string arg)
    {
        if (arg == "-c" ||
            arg.StartsWith("-c", StringComparison.Ordinal) && arg.Length > 2 && !arg.StartsWith("--", StringComparison.Ordinal))
        {
            return true;
        }

        return arg.Equals("--config-env", StringComparison.OrdinalIgnoreCase) ||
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
               arg.StartsWith("--receive-pack=", StringComparison.OrdinalIgnoreCase);
    }

    private static Result ValidateNodeArgs(IReadOnlyList<string> args)
    {
        foreach (var arg in args)
        {
            if (arg == "--") break;

            if (arg.Equals("-e", StringComparison.Ordinal) ||
                arg.Equals("--eval", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--eval=", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("-p", StringComparison.Ordinal) ||
                arg.Equals("--print", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--print=", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("-r", StringComparison.Ordinal) ||
                arg.Equals("--require", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--require=", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--import", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--import=", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--input-type", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--input-type=", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--loader", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--loader=", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--experimental-loader", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--experimental-loader=", StringComparison.OrdinalIgnoreCase))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Forbidden node flag blocked by Gate 2 anti-bypass policy: '{arg}'.");
            }

            // Combined short flags like -pe, -er, -pr
            if (arg.Length > 2 && arg[0] == '-' && arg[1] != '-')
            {
                var flags = arg[1..];
                if (flags.Contains('e') || flags.Contains('p') || flags.Contains('r'))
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
        foreach (var arg in args)
        {
            if (arg == "--") break;
            if (!arg.StartsWith('-')) break; // Stop at script path so script arguments can use -c / -m freely

            if (arg.Equals("-c", StringComparison.Ordinal) ||
                arg.Equals("-m", StringComparison.Ordinal))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Forbidden python flag blocked by Gate 2 anti-bypass policy: '{arg}'.");
            }

            // Combined short flags or attached values like -uc, -um, -Bc, -cprint(1), -mhttp.server
            if (arg.Length > 2 && arg[0] == '-' && arg[1] != '-')
            {
                var flags = arg[1..];
                if (flags.Contains('c') || flags.Contains('m'))
                {
                    return Result.Failure(
                        HaspraErrorCodes.GuardrailBlocked,
                        2,
                        $"Forbidden python short flag blocked by Gate 2 anti-bypass policy: '{arg}'.");
                }
            }
        }

        return Result.Success();
    }

    private static Result ValidateNpmArgs(IReadOnlyList<string> args)
    {
        string? subcommand = null;
        foreach (var arg in args)
        {
            if (arg.Equals("--script-shell", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--script-shell=", StringComparison.OrdinalIgnoreCase))
            {
                return Result.Failure(
                    HaspraErrorCodes.GuardrailBlocked,
                    2,
                    $"Forbidden npm flag blocked by Gate 2 anti-bypass policy: '{arg}'.");
            }

            if (subcommand is null && !arg.StartsWith('-'))
            {
                subcommand = arg;
            }
        }

        if (subcommand is not null &&
            (subcommand.Equals("exec", StringComparison.OrdinalIgnoreCase) ||
             subcommand.Equals("x", StringComparison.OrdinalIgnoreCase) ||
             subcommand.Equals("npx", StringComparison.OrdinalIgnoreCase)))
        {
            return Result.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                $"npm subcommand '{subcommand}' is blocked by Gate 2 anti-bypass policy.");
        }

        return Result.Success();
    }

    private static Result ValidateDotnetArgs(IReadOnlyList<string> args)
    {
        string? subcommand = null;
        foreach (var arg in args)
        {
            if (!arg.StartsWith('-'))
            {
                subcommand = arg;
                break;
            }
        }

        if (subcommand is not null &&
            (subcommand.Equals("fsi", StringComparison.OrdinalIgnoreCase) ||
             subcommand.Equals("tool", StringComparison.OrdinalIgnoreCase)))
        {
            return Result.Failure(
                HaspraErrorCodes.GuardrailBlocked,
                2,
                $"dotnet subcommand '{subcommand}' is blocked by Gate 2 anti-bypass policy.");
        }

        return Result.Success();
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

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeoutMilliseconds);

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

            await proc.StandardInput.WriteAsync(payloadJson.AsMemory(), timeoutCts.Token).ConfigureAwait(false);
            await proc.StandardInput.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
            proc.StandardInput.Close();

            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            var stdout = (await stdoutTask.ConfigureAwait(false)).Trim();
            var stderr = (await stderrTask.ConfigureAwait(false)).Trim();

            if (proc.ExitCode != 0)
            {
                logger.LogWarning("sdlc-guardrails.mjs exited with non-zero code {ExitCode}. Stderr: {Stderr}",
                    proc.ExitCode, stderr);
                return Result.Failure(
                    HaspraErrorCodes.GuardrailUnavailable,
                    2,
                    $"Fail-closed: sdlc-guardrails.mjs exited with code {proc.ExitCode}.");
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
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKillTree(proc);
            return Result.Failure(
                HaspraErrorCodes.GuardrailUnavailable,
                2,
                $"Fail-closed: sdlc-guardrails.mjs timed out after {TimeoutMilliseconds}ms.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TryKillTree(proc);
            logger.LogWarning(ex, "sdlc-guardrails.mjs execution error.");
            return Result.Failure(
                HaspraErrorCodes.GuardrailUnavailable,
                2,
                $"Fail-closed: sdlc-guardrails.mjs execution failed: {ex.Message}");
        }
        finally
        {
            proc?.Dispose();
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
