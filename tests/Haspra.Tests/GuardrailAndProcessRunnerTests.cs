using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Haspra.Core;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Features.Approvals;
using Haspra.Core.Mediator;
using Haspra.Core.Mediator.Behaviors;
using Haspra.Execution;
using Haspra.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Haspra.Tests;

public sealed class GuardrailAndProcessRunnerTests : IDisposable
{
    private readonly TestWorkspaceFixture _fixture = new();

    private SdlcGuardrailBridge CreateBridge(string? sdlcBundlePath) =>
        new(
            Options.Create(new HaspraOptions { SdlcBundlePath = sdlcBundlePath }),
            new WorkspacePathGuard(new HaspraPathProvider(_fixture.DataDir)),
            NullLogger<SdlcGuardrailBridge>.Instance);

    [Fact]
    public async Task SdlcGuardrailBridge_AllowAndDenyJsonExit0_AndFailClosedEnvPropagated()
    {
        var hooksDir = Path.Combine(_fixture.SdlcDir, "hooks");
        Directory.CreateDirectory(hooksDir);
        var scriptPath = Path.Combine(hooksDir, "sdlc-guardrails.mjs");

        // Echoes allow unless CommandLine contains "forbidden-token" OR SDLC_GUARDRAIL_FAIL_CLOSED !== "1"
        await File.WriteAllTextAsync(scriptPath, """
            import fs from 'node:fs';
            const raw = fs.readFileSync(0, 'utf8');
            const data = JSON.parse(raw);
            if (process.env.SDLC_GUARDRAIL_FAIL_CLOSED !== '1') {
              console.log(JSON.stringify({ decision: 'deny', reason: 'Missing SDLC_GUARDRAIL_FAIL_CLOSED=1' }));
              process.exit(0);
            }
            const cmd = data?.tool_input?.CommandLine ?? '';
            if (cmd.includes('forbidden-token')) {
              console.log(JSON.stringify({ decision: 'deny', reason: '[SDLC Guardrail] Forbidden command pattern blocked' }));
            } else {
              console.log(JSON.stringify({ decision: 'allow' }));
            }
            """, new UTF8Encoding(false));

        var bridge = CreateBridge(_fixture.SdlcDir);
        Assert.Equal("Linked", bridge.GuardrailStatus);

        var allowRes = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: "dotnet",
            Arguments: ["test", "Haspra.slnx"]));
        Assert.True(allowRes.IsSuccess, allowRes.Error?.Message);
        Assert.True(allowRes.Value!.UsedSdlcScript);
        Assert.Contains("sdlc-guardrails.mjs", allowRes.Value.RulesChecked);

        var denyRes = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: "dotnet",
            Arguments: ["test", "Haspra.slnx", "--filter", "forbidden-token"]));
        Assert.True(denyRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailBlocked, denyRes.Error!.ErrorCode);
        Assert.Contains("Forbidden command pattern blocked", denyRes.Error.Message);

        // Non-allowlisted dotnet subcommand (e.g. dotnet ef) is blocked statically at Gate 2
        var efRes = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: "dotnet",
            Arguments: ["ef", "database", "update"]));
        Assert.True(efRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailBlocked, efRes.Error!.ErrorCode);
        Assert.Equal(2, efRes.Error.Gate);
    }

    [Fact]
    public async Task SdlcGuardrailBridge_FailClosed_OnTimeout_NonZeroExit_MalformedJson_AndMissingScript()
    {
        var hooksDir = Path.Combine(_fixture.SdlcDir, "hooks");
        Directory.CreateDirectory(hooksDir);
        var scriptPath = Path.Combine(hooksDir, "sdlc-guardrails.mjs");

        var bridge = CreateBridge(_fixture.SdlcDir);
        bridge.TimeoutMilliseconds = 600;

        var spec = new GuardrailCommandSpec(_fixture.WorkspaceDir, _fixture.WorkspaceDir, Executable: "dotnet", Arguments: ["build"]);

        // 1. Timeout -> GUARDRAIL_UNAVAILABLE
        await File.WriteAllTextAsync(scriptPath, "setTimeout(() => console.log('{\"decision\":\"allow\"}'), 5000);", new UTF8Encoding(false));
        var timeoutRes = await bridge.EvaluateAndResolveAsync(spec);
        Assert.True(timeoutRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailUnavailable, timeoutRes.Error!.ErrorCode);

        // 2. Crash / non-zero exit -> GUARDRAIL_UNAVAILABLE
        await File.WriteAllTextAsync(scriptPath, "process.exit(2);", new UTF8Encoding(false));
        var crashRes = await bridge.EvaluateAndResolveAsync(spec);
        Assert.True(crashRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailUnavailable, crashRes.Error!.ErrorCode);

        // 3. Malformed JSON -> GUARDRAIL_UNAVAILABLE
        await File.WriteAllTextAsync(scriptPath, "console.log('NOT_JSON');", new UTF8Encoding(false));
        var badJsonRes = await bridge.EvaluateAndResolveAsync(spec);
        Assert.True(badJsonRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailUnavailable, badJsonRes.Error!.ErrorCode);

        // 4. Missing script when SdlcBundlePath is configured -> GUARDRAIL_UNAVAILABLE
        File.Delete(scriptPath);
        var missingRes = await bridge.EvaluateAndResolveAsync(spec);
        Assert.True(missingRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailUnavailable, missingRes.Error!.ErrorCode);
    }

    [Fact]
    public async Task SdlcGuardrailBridge_MonorepoDualLayout_AndVerifyGatePresetResolution()
    {
        var monoHooks = Path.Combine(_fixture.SdlcDir, "plugins", "antigravity-sdlc", "hooks");
        var monoScripts = Path.Combine(_fixture.SdlcDir, "plugins", "antigravity-sdlc", "scripts");
        Directory.CreateDirectory(monoHooks);
        Directory.CreateDirectory(monoScripts);

        await File.WriteAllTextAsync(
            Path.Combine(monoHooks, "sdlc-guardrails.mjs"),
            "console.log(JSON.stringify({ decision: 'allow' }));",
            new UTF8Encoding(false));
        var verifyScript = Path.Combine(monoScripts, "verify-gate.mjs");
        await File.WriteAllTextAsync(verifyScript, "console.log('PASS');", new UTF8Encoding(false));

        var bridge = CreateBridge(_fixture.SdlcDir);

        var res = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Preset: "verify_gate",
            PresetFlags: ["--strict", "--skip-security"]));

        Assert.True(res.IsSuccess, res.Error?.Message);
        Assert.Equal("node", res.Value!.ResolvedExecutable);
        Assert.Equal(verifyScript, res.Value.ResolvedArguments[0]);
        Assert.Equal("--target-dir", res.Value.ResolvedArguments[1]);
        Assert.Equal(_fixture.WorkspaceDir, res.Value.ResolvedArguments[2]);
        Assert.Contains("--no-custom-commands", res.Value.ResolvedArguments);
        Assert.Contains("--strict", res.Value.ResolvedArguments);
        Assert.Contains("--skip-security", res.Value.ResolvedArguments);
        Assert.Contains("verify_gate:no_custom_commands", res.Value.RulesChecked);

        // Forbidden preset flag rejected
        var badFlag = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Preset: "verify_gate",
            PresetFlags: ["--eval"]));
        Assert.True(badFlag.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailBlocked, badFlag.Error!.ErrorCode);
    }

    [Fact]
    public void SdlcBundleLayoutResolver_CrossOsTildeExpansion_TriLayout_AndDetectDefaultGemini()
    {
        var fakeHome = Path.Combine(_fixture.TempRoot, "fake-home");
        var geminiRoot = Path.Combine(fakeHome, ".gemini");
        Directory.CreateDirectory(geminiRoot);

        // Cross-OS ~ expansion (both forward slash and backslash)
        Assert.Equal(Path.GetFullPath(fakeHome), SdlcBundleLayoutResolver.NormalizeBundleRoot("~", fakeHome));
        Assert.Equal(Path.GetFullPath(geminiRoot), SdlcBundleLayoutResolver.NormalizeBundleRoot("~/.gemini", fakeHome));
        Assert.Equal(Path.GetFullPath(geminiRoot), SdlcBundleLayoutResolver.NormalizeBundleRoot(@"~\.gemini", fakeHome));
        Assert.Equal(
            Path.GetFullPath(Path.Combine(geminiRoot, "config", "plugins")),
            SdlcBundleLayoutResolver.NormalizeBundleRoot(@"~/.gemini/config\plugins", fakeHome));

        // Never expand ~otheruser/...
        var otherUserNormalized = SdlcBundleLayoutResolver.NormalizeBundleRoot("~otheruser/.gemini", fakeHome);
        Assert.NotNull(otherUserNormalized);
        Assert.Contains("~otheruser", otherUserNormalized, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.GetFullPath(fakeHome), otherUserNormalized, StringComparison.OrdinalIgnoreCase);

        // Empty / control chars / tilde traversal / Windows drive reset return null
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot(null, fakeHome));
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot("   ", fakeHome));
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot("~/.gemini\n", fakeHome));
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot("~/.gemini\0", fakeHome));
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot("~/.gemini\t", fakeHome));
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot("~/.gemini\u001b", fakeHome));
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot("~/../etc", fakeHome));
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot(@"~\..\Windows", fakeHome));
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot("~/D:/evil", fakeHome));
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot("~/sub/C:evil", fakeHome));

        // Before scripts exist: not detected as valid bundle
        Assert.Null(SdlcBundleLayoutResolver.DetectDefaultGeminiBundlePath(fakeHome));
        var beforeValidation = SdlcBundleLayoutResolver.ValidateBundle("~/.gemini", fakeHome);
        Assert.True(beforeValidation.IsConfigured);
        Assert.True(beforeValidation.DirectoryExists);
        Assert.Null(beforeValidation.GuardrailsScriptPath);
        Assert.Null(beforeValidation.VerifyGateScriptPath);

        // Create Layout 3 hooks/sdlc-guardrails.mjs -> detected as portable "~/.gemini"
        var layout3Hooks = Path.Combine(geminiRoot, "config", "plugins", "antigravity-sdlc", "hooks");
        Directory.CreateDirectory(layout3Hooks);
        var guardrailFile = Path.Combine(layout3Hooks, "sdlc-guardrails.mjs");
        File.WriteAllText(guardrailFile, "console.log(JSON.stringify({ decision: 'allow' }));", new UTF8Encoding(false));

        Assert.Equal("~/.gemini", SdlcBundleLayoutResolver.DetectDefaultGeminiBundlePath(fakeHome));
        var partialValidation = SdlcBundleLayoutResolver.ValidateBundle("~/.gemini", fakeHome);
        Assert.Equal(Path.GetFullPath(guardrailFile), partialValidation.GuardrailsScriptPath);
        Assert.Null(partialValidation.VerifyGateScriptPath);

        // Add Layout 3 scripts/verify-gate.mjs -> both scripts resolved
        var layout3Scripts = Path.Combine(geminiRoot, "config", "plugins", "antigravity-sdlc", "scripts");
        Directory.CreateDirectory(layout3Scripts);
        var verifyFile = Path.Combine(layout3Scripts, "verify-gate.mjs");
        File.WriteAllText(verifyFile, "console.log('PASS');", new UTF8Encoding(false));

        var fullValidation = SdlcBundleLayoutResolver.ValidateBundle("~/.gemini", fakeHome);
        Assert.Equal(Path.GetFullPath(guardrailFile), fullValidation.GuardrailsScriptPath);
        Assert.Equal(Path.GetFullPath(verifyFile), fullValidation.VerifyGateScriptPath);
    }

    [Fact]
    public async Task SdlcGuardrailBridge_InstalledGeminiTriLayout_AndTruthfulGuardrailStatus()
    {
        // 1. Unconfigured -> SilentSkip
        var silentBridge = CreateBridge(null);
        Assert.Equal("SilentSkip", silentBridge.GuardrailStatus);

        // 2. Configured directory missing sdlc-guardrails.mjs -> MissingScript + fail-closed message mentions all 3 layouts
        var emptyBundleDir = Path.Combine(_fixture.TempRoot, "empty-gemini");
        Directory.CreateDirectory(emptyBundleDir);
        var missingBridge = CreateBridge(emptyBundleDir);
        Assert.Equal("MissingScript", missingBridge.GuardrailStatus);

        var missingRes = await missingBridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: "dotnet",
            Arguments: ["build"]));
        Assert.True(missingRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailUnavailable, missingRes.Error!.ErrorCode);
        Assert.Contains("plugins/antigravity-sdlc", missingRes.Error.Message, StringComparison.Ordinal);
        Assert.Contains("config/plugins/antigravity-sdlc", missingRes.Error.Message, StringComparison.Ordinal);

        // 3. Simulated ~/.gemini installed Layout 3 -> Linked + executes guardrails + resolves verify_gate preset
        var installedHooks = Path.Combine(emptyBundleDir, "config", "plugins", "antigravity-sdlc", "hooks");
        var installedScripts = Path.Combine(emptyBundleDir, "config", "plugins", "antigravity-sdlc", "scripts");
        Directory.CreateDirectory(installedHooks);
        Directory.CreateDirectory(installedScripts);

        await File.WriteAllTextAsync(
            Path.Combine(installedHooks, "sdlc-guardrails.mjs"),
            "console.log(JSON.stringify({ decision: 'allow' }));",
            new UTF8Encoding(false));
        var verifyScript = Path.Combine(installedScripts, "verify-gate.mjs");
        await File.WriteAllTextAsync(verifyScript, "console.log('PASS');", new UTF8Encoding(false));

        Assert.Equal("Linked", missingBridge.GuardrailStatus);

        var execRes = await missingBridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: "dotnet",
            Arguments: ["test", "Haspra.slnx"]));
        Assert.True(execRes.IsSuccess, execRes.Error?.Message);
        Assert.True(execRes.Value!.UsedSdlcScript);
        Assert.Contains("sdlc-guardrails.mjs", execRes.Value.RulesChecked);

        var presetRes = await missingBridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Preset: "verify_gate",
            PresetFlags: ["--strict"]));
        Assert.True(presetRes.IsSuccess, presetRes.Error?.Message);
        Assert.Equal("node", presetRes.Value!.ResolvedExecutable);
        Assert.Equal(Path.GetFullPath(verifyScript), presetRes.Value.ResolvedArguments[0]);
    }

    [Fact]
    public async Task SdlcBundleLayoutResolver_AndBridge_FailClosedOnEscapingSymlinkOrJunction_ForGuardrailsAndVerifyGate()
    {
        var outsideDir = Path.Combine(_fixture.TempRoot, "outside-sdlc-scripts");
        Directory.CreateDirectory(outsideDir);
        var outsideGuardrails = Path.Combine(outsideDir, "sdlc-guardrails.mjs");
        var outsideVerifyGate = Path.Combine(outsideDir, "verify-gate.mjs");
        await File.WriteAllTextAsync(outsideGuardrails, "console.log(JSON.stringify({ decision: 'allow' }));", new UTF8Encoding(false));
        await File.WriteAllTextAsync(outsideVerifyGate, "console.log('PASS');", new UTF8Encoding(false));

        // 1. Intermediate directory symlink/junction escape on hooks/ -> fail-closed (null, MissingScript, GUARDRAIL_UNAVAILABLE)
        var escapedHooksBundle = Path.Combine(_fixture.TempRoot, "escaped-hooks-bundle");
        Directory.CreateDirectory(escapedHooksBundle);
        CreateDirectoryLinkOrJunction(Path.Combine(escapedHooksBundle, "hooks"), outsideDir);

        Assert.Null(SdlcBundleLayoutResolver.ResolveScriptPath(escapedHooksBundle, "hooks", "sdlc-guardrails.mjs"));
        var hooksValidation = SdlcBundleLayoutResolver.ValidateBundle(escapedHooksBundle);
        Assert.Null(hooksValidation.GuardrailsScriptPath);

        var escapedHooksBridge = CreateBridge(escapedHooksBundle);
        Assert.Equal("MissingScript", escapedHooksBridge.GuardrailStatus);
        var hooksEval = await escapedHooksBridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: "dotnet",
            Arguments: ["build"]));
        Assert.True(hooksEval.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailUnavailable, hooksEval.Error!.ErrorCode);

        // 2. Valid hooks/ inside bundle, but intermediate directory symlink/junction escape on scripts/ -> verify_gate GUARDRAIL_UNAVAILABLE
        var escapedVerifyBundle = Path.Combine(_fixture.TempRoot, "escaped-verify-bundle");
        var safeHooksDir = Path.Combine(escapedVerifyBundle, "hooks");
        Directory.CreateDirectory(safeHooksDir);
        await File.WriteAllTextAsync(
            Path.Combine(safeHooksDir, "sdlc-guardrails.mjs"),
            "console.log(JSON.stringify({ decision: 'allow' }));",
            new UTF8Encoding(false));
        CreateDirectoryLinkOrJunction(Path.Combine(escapedVerifyBundle, "scripts"), outsideDir);

        Assert.Null(SdlcBundleLayoutResolver.ResolveScriptPath(escapedVerifyBundle, "scripts", "verify-gate.mjs"));
        var escapedVerifyBridge = CreateBridge(escapedVerifyBundle);
        Assert.Equal("Linked", escapedVerifyBridge.GuardrailStatus);
        var verifyEval = await escapedVerifyBridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Preset: "verify_gate"));
        Assert.True(verifyEval.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailUnavailable, verifyEval.Error!.ErrorCode);

        // 3. Direct file symlink escaping bundle root (best-effort on unprivileged Windows)
        var escapedFileBundle = Path.Combine(_fixture.TempRoot, "escaped-file-bundle");
        var escapedFileHooks = Path.Combine(escapedFileBundle, "hooks");
        Directory.CreateDirectory(escapedFileHooks);
        try
        {
            File.CreateSymbolicLink(Path.Combine(escapedFileHooks, "sdlc-guardrails.mjs"), outsideGuardrails);
            Assert.Null(SdlcBundleLayoutResolver.ResolveScriptPath(escapedFileBundle, "hooks", "sdlc-guardrails.mjs"));
        }
        catch when (OperatingSystem.IsWindows())
        {
            // Unprivileged Windows runner may disallow file symlinks; directory junction checks above still execute.
        }

        // 4. Internal directory link staying strictly inside bundle root -> allowed
        var internalLinkBundle = Path.Combine(_fixture.TempRoot, "internal-link-bundle");
        var realInternalHooks = Path.Combine(internalLinkBundle, "internal-real-hooks");
        Directory.CreateDirectory(realInternalHooks);
        var realInternalScript = Path.Combine(realInternalHooks, "sdlc-guardrails.mjs");
        await File.WriteAllTextAsync(realInternalScript, "console.log(JSON.stringify({ decision: 'allow' }));", new UTF8Encoding(false));
        CreateDirectoryLinkOrJunction(Path.Combine(internalLinkBundle, "hooks"), realInternalHooks);

        var resolvedInternal = SdlcBundleLayoutResolver.ResolveScriptPath(internalLinkBundle, "hooks", "sdlc-guardrails.mjs");
        Assert.NotNull(resolvedInternal);
        Assert.True(File.Exists(resolvedInternal));
    }

    private static void CreateDirectoryLinkOrJunction(string linkPath, string targetDir)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetDir);
        }
        catch when (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add("mklink");
            psi.ArgumentList.Add("/J");
            psi.ArgumentList.Add(linkPath);
            psi.ArgumentList.Add(targetDir);

            using var proc = Process.Start(psi)!;
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            Assert.True(proc.WaitForExit(5000), "mklink /J timed out.");
            var stdout = outTask.GetAwaiter().GetResult();
            var stderr = errTask.GetAwaiter().GetResult();
            Assert.True(proc.ExitCode == 0, $"mklink /J failed (exit {proc.ExitCode}): {stderr}\n{stdout}");
        }
    }

    [Theory]
    [InlineData("git", new[] { "-c", "core.fsmonitor=evil", "status" })]
    [InlineData("git", new[] { "--config-env=foo=BAR", "status" })]
    [InlineData("git", new[] { "--git-dir=/tmp/x", "status" })]
    [InlineData("git", new[] { "--work-tree=.", "status" })]
    [InlineData("git", new[] { "--exec-path=/tmp", "status" })]
    [InlineData("git", new[] { "diff", "--ext-diff" })]
    [InlineData("git", new[] { "diff", "--no-index", "a", "b" })]
    [InlineData("git", new[] { "push", "origin", "main" })]
    [InlineData("git", new[] { "branch", "-D", "feature" })]
    [InlineData("node", new[] { "-e", "console.log(1)" })]
    [InlineData("node", new[] { "--eval=console.log(1)" })]
    [InlineData("node", new[] { "-p", "1+1" })]
    [InlineData("node", new[] { "--print", "1+1" })]
    [InlineData("node", new[] { "-r", "./preload.js", "app.js" })]
    [InlineData("node", new[] { "--require=./preload.js", "app.js" })]
    [InlineData("node", new[] { "--import", "./preload.mjs", "app.js" })]
    [InlineData("node", new[] { "--input-type=module" })]
    [InlineData("node", new[] { "-pe", "1+1" })]
    [InlineData("python", new[] { "-c", "import os" })]
    [InlineData("python", new[] { "-m", "http.server" })]
    [InlineData("python", new[] { "-uc", "print(1)" })]
    [InlineData("npm", new[] { "exec", "evil-pkg" })]
    [InlineData("npm", new[] { "npx", "evil-pkg" })]
    [InlineData("dotnet", new[] { "fsi", "script.fsx" })]
    [InlineData("dotnet", new[] { "tool", "install", "evil" })]
    [InlineData("python", new[] { "-W", "ignore", "-c", "print(1)" })]
    [InlineData("python", new[] { "-X", "utf8", "-m", "http.server" })]
    [InlineData("python", new[] { "-uW", "ignore", "-c", "print(1)" })]
    [InlineData("python", new[] { "-BX", "utf8", "-m", "http.server" })]
    [InlineData("python", new[] { "-uWignore", "-c", "print(1)" })]
    [InlineData("python", new[] { "-BWc", "print(1)" })]
    [InlineData("python", new[] { "-Bm", "http.server" })]
    [InlineData("python", new[] { "-cprint(1)" })]
    [InlineData("python", new[] { "-mhttp.server" })]
    [InlineData("npm", new string[0])]
    [InlineData("npm", new[] { "--prefix", ".", "exec", "evil" })]
    [InlineData("npm", new[] { "-C", ".", "x", "evil" })]
    [InlineData("npm", new[] { "--omit", "dev", "exec", "evil" })]
    [InlineData("npm", new[] { "--include", "dev", "x", "evil" })]
    [InlineData("npm", new[] { "--os", "linux", "exec", "evil" })]
    [InlineData("npm", new[] { "--version", "exec", "evil" })]
    [InlineData("npm", new[] { "run", "test", "--node-options=--require=./a.js" })]
    [InlineData("npm", new[] { "run", "test", "--node-options", "--require=./a.js" })]
    [InlineData("npm", new[] { "run", "test", "--node-opt=--require=./a.js" })]
    [InlineData("npm", new[] { "run", "test", "-node-options=--require=./a.js" })]
    [InlineData("npm", new[] { "run", "test", "--script-sh=cmd" })]
    [InlineData("npm", new[] { "run", "test", "--scr=cmd" })]
    [InlineData("npm", new[] { "run", "test", "-script-shell=cmd" })]
    [InlineData("npm", new[] { "run", "test", "--prefi=../x" })]
    [InlineData("npm", new[] { "run", "test", "--userc=.npmrc" })]
    [InlineData("npm", new[] { "run", "test", "--globalc=.npmrc" })]
    [InlineData("npm", new[] { "run", "test", "-sC", "../x" })]
    [InlineData("npm", new[] { "c", "set", "script-shell=cmd" })]
    [InlineData("npm", new[] { "set", "foo=bar" })]
    [InlineData("npm", new[] { "pkg", "set", "scripts.test=evil" })]
    [InlineData("npm", new[] { "publish" })]
    [InlineData("npm", new[] { "create", "evil" })]
    [InlineData("npm", new[] { "init", "evil" })]
    [InlineData("npm", new[] { "--userconfig=.npmrc", "test" })]
    [InlineData("dotnet", new[] { "--fx-version", "10.0.0", "tool", "list" })]
    [InlineData("dotnet", new[] { "--roll-forward", "LatestMinor", "fsi" })]
    [InlineData("dotnet", new[] { "exec", "evil.dll" })]
    [InlineData("dotnet", new[] { "build", "/p:CustomBeforeMicrosoftCommonTargets=evil.targets" })]
    [InlineData("dotnet", new[] { "build", "--p:CustomBeforeMicrosoftCommonTargets=evil.targets" })]
    [InlineData("dotnet", new[] { "build", "-p:Foo=1,CustomBeforeMicrosoftCommonTargets=evil.targets" })]
    [InlineData("dotnet", new[] { "build", "--p", "Foo=1,CustomAfterMicrosoftCommonTargets=evil.targets" })]
    [InlineData("git", new[] { "-C../other", "status" })]
    [InlineData("git", new[] { "-C/tmp", "show", "HEAD:x" })]
    [InlineData("git", new[] { "diff", "--output=pwned.txt" })]
    [InlineData("git", new[] { "log", "-p", "--output=pwned.txt" })]
    [InlineData("git", new[] { "show", "HEAD:.env" })]
    [InlineData("node", new[] { "--env-file=.env", "app.js" })]
    [InlineData("node", new[] { "--run", "build" })]
    [InlineData("node", new[] { "--test-reporter=evil.js" })]
    [InlineData("node", new[] { "--inspect-brk", "app.js" })]
    [InlineData("node", new[] { "--diagnostic-dir", "./d", "script.js" })]
    [InlineData("node", new[] { "--diagnostic-dir=./d", "script.js" })]
    [InlineData("node", new[] { "--cpu-prof-dir=./d", "script.js" })]
    [InlineData("node", new[] { "--heap-prof-dir", "./d", "script.js" })]
    [InlineData("node", new[] { "--redirect-warnings", "./w", "script.js" })]
    [InlineData("node", new[] { "--openssl-config", "./o", "script.js" })]
    [InlineData("node", new[] { "--env_file=.env", "script.js" })]
    [InlineData("node", new[] { "--env_file", ".env", "script.js" })]
    [InlineData("node", new[] { "--env_file_if_exists=.env", "script.js" })]
    [InlineData("node", new[] { "--diagnostic_dir", "./d", "script.js" })]
    [InlineData("node", new[] { "--cpu_prof_dir=./d", "script.js" })]
    [InlineData("node", new[] { "--cpu_prof_dir", "./d", "script.js" })]
    [InlineData("node", new[] { "--heap_prof_dir=./d", "script.js" })]
    [InlineData("node", new[] { "--redirect_warnings=./w", "script.js" })]
    [InlineData("node", new[] { "--openssl_config=./o", "script.js" })]
    [InlineData("node", new[] { "--experimental_loader=./l.mjs", "script.js" })]
    [InlineData("node", new[] { "--input_type=module", "script.js" })]
    [InlineData("node", new[] { "--inspect_brk", "script.js" })]
    [InlineData("node", new[] { "--test_reporter=evil.js", "script.js" })]
    [InlineData("node", new[] { "--report-directory=./r", "script.js" })]
    [InlineData("node", new[] { "--report_directory=./r", "script.js" })]
    [InlineData("node", new[] { "--report-filename=r.json", "script.js" })]
    [InlineData("node", new[] { "--report_filename=r.json", "script.js" })]
    [InlineData("npm", new[] { "install" })]
    [InlineData("npm", new[] { "i" })]
    [InlineData("npm", new[] { "ci" })]
    [InlineData("npm", new[] { "rebuild" })]
    [InlineData("python", new[] { "-X", "pycache_prefix=/outside", "script.py" })]
    [InlineData("python", new[] { "-Xpycache_prefix=/outside", "script.py" })]
    [InlineData("python", new[] { "-BX", "pycache_prefix=/outside", "script.py" })]
    [InlineData("python", new[] { "-BXpycache_prefix=/outside", "script.py" })]
    [InlineData("git", new[] { "diff" })]
    [InlineData("git", new[] { "diff", "-O.env" })]
    [InlineData("git", new[] { "diff", "-O../outside.txt" })]
    [InlineData("git", new[] { "log", "-p" })]
    [InlineData("git", new[] { "log", "--raw" })]
    [InlineData("git", new[] { "log", "HEAD~1..HEAD", "--oneline" })]
    [InlineData("git", new[] { "show", "HEAD" })]
    [InlineData("git", new[] { "status", "-O.env" })]
    [InlineData("git", new[] { "status", "-O", ".env" })]
    [InlineData("git", new[] { "status", "--orderfile=.env" })]
    [InlineData("git", new[] { "status", "--orderfile", ".env" })]
    [InlineData("git", new[] { "status", "--mailmap=.env" })]
    [InlineData("git", new[] { "status", "--mailmap", ".env" })]
    [InlineData("git", new[] { "status", "--attr-source=HEAD" })]
    [InlineData("git", new[] { "status", "--attr-source", "HEAD" })]
    [InlineData("git", new[] { "rev-parse", "HEAD:.env" })]
    [InlineData("git", new[] { "status", "--", ".env" })]
    [InlineData("dotnet", new string[0])]
    [InlineData("dotnet", new[] { "run" })]
    [InlineData("dotnet", new[] { "msbuild" })]
    [InlineData("dotnet", new[] { "new" })]
    [InlineData("dotnet", new[] { "nuget" })]
    [InlineData("dotnet", new[] { "ef", "database", "update" })]
    [InlineData("dotnet", new[] { "--depsfile", "evil.json", "build" })]
    [InlineData("dotnet", new[] { "--additionalprobingpath", "/tmp", "build" })]
    [InlineData("dotnet", new[] { "--runtimeconfig", "evil.json", "build" })]
    [InlineData("dotnet", new[] { "--additional-deps", "evil.json", "build" })]
    [InlineData("dotnet", new[] { "--version", "build" })]
    [InlineData("dotnet", new[] { "build", "@evil.rsp" })]
    [InlineData("dotnet", new[] { "build", "-p:PostBuildEvent=calc" })]
    [InlineData("dotnet", new[] { "build", "-p:PreBuildEvent=calc" })]
    [InlineData("dotnet", new[] { "build", "-p:CscToolExe=powershell.exe" })]
    [InlineData("dotnet", new[] { "build", "-p:DirectoryBuildPropsPath=evil.props" })]
    [InlineData("dotnet", new[] { "build", "-p:InitialTargets=Evil" })]
    [InlineData("dotnet", new[] { "build", "-p:RunCommand=cmd" })]
    [InlineData("dotnet", new[] { "build", "-p:Configuration=Release,PostBuildEvent=calc" })]
    [InlineData("dotnet", new[] { "build", "-p:Configuration=Release;MalformedNoEquals" })]
    [InlineData("dotnet", new[] { "build", "-p" })]
    [InlineData("dotnet", new[] { "build", "-p:" })]
    [InlineData("dotnet", new[] { "build", "-rp:PostBuildEvent=calc" })]
    [InlineData("dotnet", new[] { "build", "/rp:PostBuildEvent=calc" })]
    [InlineData("dotnet", new[] { "build", "--rp:PostBuildEvent=calc" })]
    [InlineData("dotnet", new[] { "build", "-restoreProperty:CscToolExe=powershell.exe" })]
    [InlineData("dotnet", new[] { "build", "--restoreProperty:DirectoryBuildPropsPath=evil.props" })]
    [InlineData("dotnet", new[] { "build", "-rp", "PostBuildEvent=calc" })]
    [InlineData("dotnet", new[] { "build", "-rp" })]
    [InlineData("dotnet", new[] { "build", "--", "-rp:PostBuildEvent=calc" })]
    [InlineData("dotnet", new[] { "build", "--", "-p:PostBuildEvent=calc" })]
    [InlineData("dotnet", new[] { "build", "--", "-t:Evil" })]
    [InlineData("dotnet", new[] { "build", "--", "@evil.rsp" })]
    [InlineData("dotnet", new[] { "test", "-s./evil.runsettings" })]
    [InlineData("dotnet", new[] { "test", "-s../evil.runsettings" })]
    [InlineData("dotnet", new[] { "test", "-S./evil.runsettings" })]
    [InlineData("dotnet", new[] { "test", "--", "RunConfiguration.TestAdaptersPaths=./evil" })]
    [InlineData("dotnet", new[] { "test", "--", "DataCollectionRunSettings.DataCollectors.DataCollector.CodeBase=./evil.dll" })]
    [InlineData("dotnet", new[] { "test", "--", "Custom.CodeBase=./evil.dll" })]
    [InlineData("dotnet", new[] { "build", "-t:Evil" })]
    [InlineData("dotnet", new[] { "build", "/t:Evil" })]
    [InlineData("dotnet", new[] { "build", "--t:Evil" })]
    [InlineData("dotnet", new[] { "build", "-target:Evil" })]
    [InlineData("dotnet", new[] { "build", "/target=Evil" })]
    [InlineData("dotnet", new[] { "build", "--target", "Evil" })]
    [InlineData("dotnet", new[] { "build", "-t", "Evil" })]
    [InlineData("dotnet", new[] { "test", "--test-adapter-path", "./evil" })]
    [InlineData("dotnet", new[] { "test", "--test-adapter-path=./evil" })]
    [InlineData("dotnet", new[] { "test", "--settings", "./evil.runsettings" })]
    [InlineData("dotnet", new[] { "test", "--settings:./evil.runsettings" })]
    [InlineData("dotnet", new[] { "test", "-s", "./evil.runsettings" })]
    [InlineData("dotnet", new[] { "test", "-s:./evil.runsettings" })]
    [InlineData("dotnet", new[] { "test", "-s=./evil.runsettings" })]
    [InlineData("dotnet", new[] { "restore", "--configfile", "./evil.config" })]
    [InlineData("dotnet", new[] { "restore", "--configfile=./evil.config" })]
    [InlineData("dotnet", new[] { "test", "--vstest-logger", "./evil" })]
    [InlineData("powershell", new[] { "-Command", "dir" })]
    [InlineData("cmd", new[] { "/c", "dir" })]
    public async Task SdlcGuardrailBridge_StaticAntiBypass_BlocksDangerousInvocationsEvenInSilentSkip(
        string executable,
        string[] arguments)
    {
        var bridge = CreateBridge(null);
        Assert.Equal("SilentSkip", bridge.GuardrailStatus);

        var res = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: executable,
            Arguments: arguments));

        Assert.True(res.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailBlocked, res.Error!.ErrorCode);
    }

    [Theory]
    [InlineData("node", new[] { "../outside.js" })]
    [InlineData("dotnet", new[] { "build", @"C:\Windows\evil.csproj" })]
    [InlineData("dotnet", new[] { "build", @"/bl:C:\Windows\evil.binlog" })]
    [InlineData("dotnet", new[] { "build", "-bl:/tmp/evil.binlog" })]
    [InlineData("dotnet", new[] { "build", "--bl:/tmp/evil.binlog" })]
    [InlineData("dotnet", new[] { "build", "/binaryLogger:/tmp/evil.binlog" })]
    [InlineData("dotnet", new[] { "build", "/flp:LogFile=/tmp/evil.log" })]
    [InlineData("dotnet", new[] { "build", "--flp:LogFile=/tmp/evil.log" })]
    [InlineData("dotnet", new[] { "build", @"-flp1:LogFile=C:\Windows\evil.log;Append" })]
    [InlineData("dotnet", new[] { "build", "-fileLoggerParameters2:LogFile=/tmp/evil.log" })]
    [InlineData("dotnet", new[] { "build", "/l:MyLogger,/tmp/evil.dll" })]
    [InlineData("dotnet", new[] { "build", "/l:MyLogger,/tmp/evil.dll,Version=1.0" })]
    [InlineData("dotnet", new[] { "build", "--l:MyLogger,/tmp/evil.dll,Version=1.0" })]
    [InlineData("dotnet", new[] { "build", "-dl:Central,/tmp/c.dll*Forward,/tmp/f.dll" })]
    [InlineData("dotnet", new[] { "build", "--dl:Central,bin/ok.dll*Forward,/tmp/f.dll" })]
    [InlineData("dotnet", new[] { "build", "-pp:/tmp/out.xml" })]
    [InlineData("dotnet", new[] { "build", "--preprocess:/tmp/out.xml" })]
    [InlineData("dotnet", new[] { "build", "-getResultOutputFile:/tmp/out.txt" })]
    [InlineData("dotnet", new[] { "build", "--getResultOutputFile:/tmp/out.txt" })]
    [InlineData("dotnet", new[] { "build", "@/tmp/evil.rsp" })]
    [InlineData("dotnet", new[] { "build", "@../outside.rsp" })]
    [InlineData("dotnet", new[] { "build", "@.env" })]
    [InlineData("dotnet", new[] { "build", "--output:/tmp/evil-out" })]
    [InlineData("dotnet", new[] { "build", "-p:Foo=1;DirectoryBuildTargetsPath=/tmp/evil.targets" })]
    [InlineData("dotnet", new[] { "build", "-p:Foo=1,DirectoryBuildTargetsPath=/tmp/evil.targets" })]
    [InlineData("dotnet", new[] { "build", "--p:Foo=1,DirectoryBuildTargetsPath=/tmp/evil.targets" })]
    [InlineData("dotnet", new[] { "build", @"/p:Foo=1;DirectoryBuildTargetsPath=C:\Windows\evil.targets" })]
    [InlineData("dotnet", new[] { "build", "-p", "Foo=1;DirectoryBuildTargetsPath=/tmp/evil.targets" })]
    [InlineData("dotnet", new[] { "build", "--property:Foo=1;DirectoryBuildTargetsPath=/tmp/evil.targets" })]
    [InlineData("dotnet", new[] { "build", "/mnt/outside/evil.csproj" })]
    [InlineData("dotnet", new[] { "test", @"--diag:C:\outside\x.log" })]
    [InlineData("dotnet", new[] { "test", @"--diag=C:\outside\x.log" })]
    [InlineData("dotnet", new[] { "test", "--diag", "../outside.log" })]
    [InlineData("dotnet", new[] { "test", "-d:../outside.log" })]
    [InlineData("dotnet", new[] { "test", "-d", "../outside.log" })]
    [InlineData("dotnet", new[] { "build", "--artifacts-path:../outside" })]
    [InlineData("dotnet", new[] { "build", "--artifacts-path", "../outside" })]
    [InlineData("dotnet", new[] { "test", "--results-directory:../outside" })]
    [InlineData("dotnet", new[] { "test", "--results-directory", "../outside" })]
    [InlineData("dotnet", new[] { "format", "--verify-no-changes", "--report:../outside.json" })]
    [InlineData("dotnet", new[] { "format", "--verify-no-changes", "--report", "../outside.json" })]
    [InlineData("dotnet", new[] { "format", "--verify-no-changes", "--binarylog:../outside.binlog" })]
    [InlineData("dotnet", new[] { "format", "--verify-no-changes", "--binarylog", "../outside.binlog" })]
    [InlineData("dotnet", new[] { "format", "--verify-no-changes", "--include:../outside" })]
    [InlineData("dotnet", new[] { "format", "--verify-no-changes", "--exclude", "../outside" })]
    [InlineData("dotnet", new[] { "restore", "--packages:../outside" })]
    [InlineData("dotnet", new[] { "restore", "--packages", "../outside" })]
    [InlineData("dotnet", new[] { "restore", "--lock-file-path:../outside/packages.lock.json" })]
    [InlineData("dotnet", new[] { "restore", "--source:file:../outside" })]
    [InlineData("dotnet", new[] { "restore", "--source", "file:///etc/passwd" })]
    [InlineData("dotnet", new[] { "publish", "--manifest:../outside.xml" })]
    [InlineData("dotnet", new[] { "build", "-ts:../outside.targets.txt" })]
    [InlineData("dotnet", new[] { "build", "/targets:../outside.targets.txt" })]
    [InlineData("dotnet", new[] { "build", "-profileEvaluation:../outside.prof.txt" })]
    [InlineData("dotnet", new[] { "build", "-irc:../outside.cache" })]
    [InlineData("dotnet", new[] { "build", "-inputResultsCaches:bin/ok.cache;../outside.cache" })]
    [InlineData("dotnet", new[] { "build", "-orc:../outside.cache" })]
    [InlineData("dotnet", new[] { "build", "/outputResultsCache:../outside.cache" })]
    [InlineData("dotnet", new[] { "build", "--unknown-switch:../outside" })]
    [InlineData("dotnet", new[] { "build", "--unknown-switch:file:../outside" })]
    [InlineData("dotnet", new[] { "test", "-d../outside.log" })]
    [InlineData("dotnet", new[] { "test", @"-dC:\outside\x.log" })]
    [InlineData("dotnet", new[] { "build", "-o../outside" })]
    [InlineData("dotnet", new[] { "build", @"-oC:\outside\out" })]
    [InlineData("dotnet", new[] { "build", "-lMyLogger,../evil.dll" })]
    [InlineData("dotnet", new[] { "build", "-r../outside" })]
    [InlineData("dotnet", new[] { "restore", "-s../outside" })]
    [InlineData("dotnet", new[] { "restore", "-sfile:../outside" })]
    [InlineData("dotnet", new[] { "build", "--", "--flp=Verbosity=minimal;LogFile=/tmp/evil.log" })]
    [InlineData("dotnet", new[] { "build", "--", "/bl:/tmp/evil.binlog" })]
    [InlineData("dotnet", new[] { "build", "--", "-o../outside" })]
    [InlineData("npm", new[] { "run", "build", "file:../outside" })]
    [InlineData("npm", new[] { "run", "build", "file:///etc/passwd" })]
    [InlineData("npm", new[] { "run", "build", "FILE:///etc/passwd" })]
    [InlineData("npm", new[] { "run", "build", "--opt=file:../outside" })]
    [InlineData("npm", new[] { "run", "build", "dep=file:../outside" })]
    [InlineData("node", new[] { "config=../outside/x.json" })]
    [InlineData("python", new[] { "foo=/outside/secret" })]
    [InlineData("python", new[] { "--", "foo=../outside/secret" })]
    [InlineData("node", new[] { ".env" })]
    [InlineData("python", new[] { "appsettings.Secrets.json" })]
    public async Task SdlcGuardrailBridge_RunChecksPathArguments_BlocksEscapeAndSecrets(
        string executable,
        string[] arguments)
    {
        var bridge = CreateBridge(null);

        var res = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: executable,
            Arguments: arguments));

        Assert.True(res.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailBlocked, res.Error!.ErrorCode);
    }

    [Theory]
    [InlineData("dotnet", new[] { "test", "Haspra.slnx", "--filter", "FullyQualifiedName~Foo", "-v", "minimal" })]
    [InlineData("dotnet", new[] { "build", "--configuration", "Release" })]
    [InlineData("dotnet", new[] { "build", "--configuration", "Release", "--no-restore", "-p:UseSharedCompilation=false" })]
    [InlineData("dotnet", new[] { "build", "-m:1", "-nr:false", "-p:UseSharedCompilation=false" })]
    [InlineData("dotnet", new[] { "build", "-r", "win-x64" })]
    [InlineData("dotnet", new[] { "build", "-rwin-x64" })]
    [InlineData("dotnet", new[] { "build", "-o", "./out" })]
    [InlineData("dotnet", new[] { "build", "-nologo", "-restore", "-noRestore", "-v:minimal" })]
    [InlineData("dotnet", new[] { "test", "--no-build", "--filter", "Foo" })]
    [InlineData("dotnet", new[] { "build", "-p", "Configuration=Release" })]
    [InlineData("dotnet", new[] { "build", "-rp:Configuration=Release" })]
    [InlineData("dotnet", new[] { "test", "--no-build" })]
    [InlineData("dotnet", new[] { "format", "--verify-no-changes" })]
    [InlineData("dotnet", new[] { "--version" })]
    [InlineData("dotnet", new[] { "--info" })]
    [InlineData("dotnet", new[] { "--list-sdks" })]
    [InlineData("dotnet", new[] { "--list-runtimes" })]
    [InlineData("dotnet", new[] { "--help" })]
    [InlineData("dotnet", new[] { "-h" })]
    [InlineData("dotnet", new[] { "build", "/p:Configuration=Release", "/v:minimal", "/nologo" })]
    [InlineData("dotnet", new[] { "build", "/bl:bin/ok.binlog" })]
    [InlineData("dotnet", new[] { "test", "--diag:bin/diag.log" })]
    [InlineData("dotnet", new[] { "build", "--artifacts-path:artifacts" })]
    [InlineData("dotnet", new[] { "test", "--results-directory:TestResults" })]
    [InlineData("git", new[] { "status", "--short" })]
    [InlineData("git", new[] { "rev-parse", "--abbrev-ref", "HEAD" })]
    [InlineData("git", new[] { "branch", "--show-current" })]
    [InlineData("git", new[] { "merge-base", "HEAD", "main" })]
    [InlineData("git", new[] { "describe", "--tags" })]
    [InlineData("npm", new[] { "run", "build" })]
    [InlineData("npm", new[] { "run-script", "build" })]
    [InlineData("npm", new[] { "test" })]
    [InlineData("npm", new[] { "run", "build", "--silent" })]
    [InlineData("npm", new[] { "run", "test", "--watch" })]
    [InlineData("npm", new[] { "run", "build", "-s", "--if-present" })]
    [InlineData("npm", new[] { "--version" })]
    [InlineData("npm", new[] { "-v" })]
    [InlineData("npm", new[] { "--help" })]
    [InlineData("node", new[] { "script.js" })]
    [InlineData("python", new[] { "script.py" })]
    public async Task SdlcGuardrailBridge_RunChecksPathArguments_AllowsNormalNonEscapingArgs(
        string executable,
        string[] arguments)
    {
        var bridge = CreateBridge(null);

        var res = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: executable,
            Arguments: arguments));

        Assert.True(res.IsSuccess, res.Error?.Message);
    }

    [Fact]
    public async Task SdlcGuardrailBridge_PythonCombinedWarningOrXFlagBeforeScriptPath_AllowsScriptArgsWithDashC()
    {
        var scriptsDir = Path.Combine(_fixture.WorkspaceDir, "scripts");
        Directory.CreateDirectory(scriptsDir);
        await File.WriteAllTextAsync(Path.Combine(scriptsDir, "check.py"), "print('ok')\n", new UTF8Encoding(false));

        var bridge = CreateBridge(null);

        var cases = new[]
        {
            new[] { "-uW", "ignore", "scripts/check.py", "-c", "foo" },
            new[] { "-BX", "utf8", "scripts/check.py", "-m", "bar" },
            new[] { "-uWignore", "scripts/check.py", "-c", "foo" }
        };

        foreach (var args in cases)
        {
            var res = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
                WorkspaceRootPath: _fixture.WorkspaceDir,
                WorkingDirectory: _fixture.WorkspaceDir,
                Executable: "python",
                Arguments: args));

            Assert.True(res.IsSuccess, $"Expected success for python {string.Join(' ', args)}, got: {res.Error?.Message}");
        }
    }

    [Theory]
    [InlineData("npm", new[] { "run", "build", "--prefix", "../x" }, false)]
    [InlineData("npm", new[] { "test", "-C", "../x" }, false)]
    [InlineData("npm", new[] { "test", "-sC", "../x" }, false)]
    [InlineData("npm", new[] { "run", "build", "--workspace", "app" }, false)]
    [InlineData("npm", new[] { "run", "build", "--work", "app" }, false)]
    [InlineData("npm", new[] { "run", "build", "--ws" }, false)]
    [InlineData("npm", new[] { "run", "build", "-sw", "app" }, false)]
    [InlineData("npm", new[] { "run", "test", "--node-options=--require=./a.js" }, false)]
    [InlineData("npm", new[] { "run", "test", "--node-opt=--require=./a.js" }, false)]
    [InlineData("npm", new[] { "run", "test", "-node-options=--require=./a.js" }, false)]
    [InlineData("npm", new[] { "run", "test", "--scr=cmd" }, false)]
    [InlineData("npm", new[] { "test", "--node-options", "--require=./a.js" }, false)]
    [InlineData("dotnet", new[] { "build", "/p:Foo=Bar" }, false)]
    [InlineData("dotnet", new[] { "test", "-p:Foo=Bar" }, false)]
    [InlineData("dotnet", new[] { "build", "--p:Foo=Bar" }, false)]
    [InlineData("dotnet", new[] { "build", "-rp:Configuration=Release" }, false)]
    [InlineData("dotnet", new[] { "build", "--restoreProperty:Configuration=Release" }, false)]
    [InlineData("dotnet", new[] { "build", "/rp:Configuration=Release" }, false)]
    [InlineData("dotnet", new[] { "build", "-ts:out.txt" }, false)]
    [InlineData("dotnet", new[] { "build", "-targets:out.txt" }, false)]
    [InlineData("dotnet", new[] { "build", "-profileEvaluation:out.txt" }, false)]
    [InlineData("dotnet", new[] { "build", "-irc:in.cache" }, false)]
    [InlineData("dotnet", new[] { "build", "-inputResultsCaches:in.cache" }, false)]
    [InlineData("dotnet", new[] { "build", "-orc:out.cache" }, false)]
    [InlineData("dotnet", new[] { "build", "-outputResultsCache:out.cache" }, false)]
    [InlineData("dotnet", new[] { "build", "-lMyLogger,a.dll" }, false)]
    [InlineData("dotnet", new[] { "build", "--", "-p:Configuration=Release" }, false)]
    [InlineData("dotnet", new[] { "build", "--", "--flp:LogFile=a.log" }, false)]
    [InlineData("dotnet", new[] { "test", "--", "RunConfiguration.ResultsDirectory=./ok" }, false)]
    [InlineData("dotnet", new[] { "format", "--verify-no-changes", "--report:out.json" }, false)]
    [InlineData("dotnet", new[] { "format", "--verify-no-changes", "--binarylog:out.binlog" }, false)]
    [InlineData("dotnet", new[] { "format", "--verify-no-changes", "--", "--report:out.json" }, false)]
    [InlineData("dotnet", new[] { "build", "-t:CustomTarget" }, false)]
    [InlineData("dotnet", new[] { "build", "--t:CustomTarget" }, false)]
    [InlineData("dotnet", new[] { "build", "/bl:a.binlog" }, false)]
    [InlineData("dotnet", new[] { "test", "-bl:a.binlog" }, false)]
    [InlineData("dotnet", new[] { "build", "--bl:a.binlog" }, false)]
    [InlineData("dotnet", new[] { "build", "/bl" }, false)]
    [InlineData("dotnet", new[] { "build", "-binaryLogger:a.binlog" }, false)]
    [InlineData("dotnet", new[] { "build", "/flp:LogFile=a.log" }, false)]
    [InlineData("dotnet", new[] { "build", "--flp:LogFile=a.log" }, false)]
    [InlineData("dotnet", new[] { "build", "-flp1:LogFile=a.log" }, false)]
    [InlineData("dotnet", new[] { "build", "/fl" }, false)]
    [InlineData("dotnet", new[] { "build", "--fl" }, false)]
    [InlineData("dotnet", new[] { "build", "-fileLoggerParameters:LogFile=a.log" }, false)]
    [InlineData("dotnet", new[] { "build", "-l:MyLogger,a.dll" }, false)]
    [InlineData("dotnet", new[] { "build", "--logger:MyLogger,a.dll" }, false)]
    [InlineData("dotnet", new[] { "build", "-dl:Central,a.dll" }, false)]
    [InlineData("dotnet", new[] { "build", "--dfl" }, false)]
    [InlineData("dotnet", new[] { "build", "-pp:out.xml" }, false)]
    [InlineData("dotnet", new[] { "build", "--preprocess:out.xml" }, false)]
    [InlineData("dotnet", new[] { "build", "-getResultOutputFile:out.txt" }, false)]
    [InlineData("dotnet", new[] { "build", "@evil.rsp" }, false)]
    [InlineData("dotnet", new[] { "format", "--", "--verify-no-changes" }, false)]
    [InlineData("dotnet", new[] { "format", "--verify-no-changes" }, true)]
    [InlineData("dotnet", new[] { "build", "--configuration", "Release" }, true)]
    [InlineData("npm", new[] { "run", "build" }, true)]
    [InlineData("npm", new[] { "run-script", "build" }, true)]
    [InlineData("npm", new[] { "run-script", "check" }, true)]
    [InlineData("npm", new[] { "run-script", "lint" }, true)]
    [InlineData("npm", new[] { "run-script", "test" }, true)]
    [InlineData("npm", new[] { "run-script", "deploy" }, false)]
    [InlineData("npm", new[] { "run-script" }, false)]
    [InlineData("npm", new[] { "run-script", "build", "--prefix", "../x" }, false)]
    [InlineData("npm", new[] { "run", "build", "--silent" }, true)]
    [InlineData("npm", new[] { "run", "test", "--watch" }, true)]
    public void Gate3PolicyEvaluator_IsSafeRunChecksCommand_EnforcesTightenedAllowlist(
        string executable,
        string[] arguments,
        bool expectedSafe)
    {
        var actual = Gate3PolicyEvaluator.IsSafeRunChecksCommand(null, executable, arguments);
        Assert.Equal(expectedSafe, actual);
    }

    [Fact]
    public async Task SdlcGuardrailBridge_ExternalCancellation_KillsGuardrailNodeProcessTree()
    {
        var hooksDir = Path.Combine(_fixture.SdlcDir, "hooks");
        Directory.CreateDirectory(hooksDir);
        var scriptPath = Path.Combine(hooksDir, "sdlc-guardrails.mjs");
        var pidFile = Path.Combine(_fixture.TempRoot, "guardrail-pid.txt");

        await File.WriteAllTextAsync(scriptPath, $$"""
            import fs from 'node:fs';
            fs.writeFileSync({{System.Text.Json.JsonSerializer.Serialize(pidFile)}}, String(process.pid), 'utf8');
            setTimeout(() => console.log(JSON.stringify({ decision: 'allow' })), 30000);
            """, new UTF8Encoding(false));

        var bridge = CreateBridge(_fixture.SdlcDir);
        bridge.TimeoutMilliseconds = 15000;

        using var cts = new CancellationTokenSource();
        var evalTask = bridge.EvaluateAndResolveAsync(
            new GuardrailCommandSpec(_fixture.WorkspaceDir, _fixture.WorkspaceDir, Executable: "dotnet", Arguments: ["build"]),
            cts.Token);

        // Wait until the child node process has finished writing and closing its PID file
        int? parsedPid = null;
        var waitDeadline = DateTime.UtcNow.AddSeconds(5);
        while (parsedPid is null && DateTime.UtcNow < waitDeadline)
        {
            if (File.Exists(pidFile))
            {
                try
                {
                    var text = (await File.ReadAllTextAsync(pidFile)).Trim();
                    if (int.TryParse(text, out var pid))
                    {
                        parsedPid = pid;
                        break;
                    }
                }
                catch (IOException)
                {
                    // Child node process may still hold the file handle momentarily on Windows
                }
            }

            await Task.Delay(25);
        }

        Assert.True(parsedPid.HasValue, "Guardrail script did not start and write its PID in time.");
        var childPid = parsedPid.Value;

        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => evalTask);

        // Verify the child node process was terminated promptly (no leak)
        var exited = false;
        var exitDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < exitDeadline)
        {
            try
            {
                using var p = Process.GetProcessById(childPid);
                if (p.HasExited)
                {
                    exited = true;
                    break;
                }
            }
            catch (ArgumentException)
            {
                exited = true;
                break;
            }

            await Task.Delay(50);
        }

        Assert.True(exited, $"Guardrail child process (PID {childPid}) was not killed on external cancellation.");
    }

    [Fact]
    public void ControlledProcessRunner_WindowsNpmCliDirectExecResolution_ZeroCmdExe()
    {
        var fakeNodeDir = Path.Combine(_fixture.TempRoot, "fake-nodejs");
        var npmBinDir = Path.Combine(fakeNodeDir, "node_modules", "npm", "bin");
        Directory.CreateDirectory(npmBinDir);

        var fakeNodeExe = Path.Combine(fakeNodeDir, "node.exe");
        var fakeNpmCli = Path.Combine(npmBinDir, "npm-cli.js");
        File.WriteAllText(fakeNodeExe, string.Empty);
        File.WriteAllText(fakeNpmCli, string.Empty);

        var resolved = ControlledProcessRunner.ResolveExecutableAndArguments(
            "npm",
            ["run", "check"],
            isWindowsOverride: true,
            pathEnvOverride: fakeNodeDir);

        Assert.True(resolved.IsSuccess, resolved.Error?.Message);
        Assert.Equal(Path.GetFullPath(fakeNodeExe), resolved.Value.FileName);
        Assert.Equal(Path.GetFullPath(fakeNpmCli), resolved.Value.Arguments[0]);
        Assert.Equal("run", resolved.Value.Arguments[1]);
        Assert.Equal("check", resolved.Value.Arguments[2]);
        Assert.DoesNotContain("cmd.exe", resolved.Value.FileName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ControlledProcessRunner_ClosesStandardInput_SanitizesEnv_RedactsSecrets_AndSpillsLargeOutput()
    {
        var helperScript = Path.Combine(_fixture.WorkspaceDir, "probe.mjs");
        await File.WriteAllTextAsync(helperScript, """
            let stdinData = '';
            process.stdin.setEncoding('utf8');
            process.stdin.on('data', chunk => stdinData += chunk);
            process.stdin.on('end', () => {
              console.log('STDIN_CLOSED_LEN=' + stdinData.length);
              console.log('HASPRA_ENV=' + (process.env.HASPRA_TEST_SECRET ?? 'SCRUBBED'));
              console.log('TOKEN_LEAK=haspra_live_SecretTokenValue1234567890');
              for (let i = 0; i < 300; i++) {
                console.log('BULK_LINE_' + String(i).padStart(3, '0') + '_0123456789abcdef0123456789abcdef');
              }
            });
            """, new UTF8Encoding(false));

        Environment.SetEnvironmentVariable("HASPRA_TEST_SECRET", "super-secret-value");
        try
        {
            using var sp = _fixture.BuildServices();
            var runner = sp.GetRequiredService<IControlledProcessRunner>();
            var spillStore = sp.GetRequiredService<ISpillCacheStore>();

            var res = await runner.ExecuteAsync(new ControlledProcessRequest(
                RequestId: "req-probe-1",
                WorkspaceAlias: "demo",
                WorkingDirectory: _fixture.WorkspaceDir,
                Executable: "node",
                Arguments: [helperScript],
                CommandSummary: "node probe.mjs",
                TimeoutSeconds: 15));

            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal(0, res.Value!.ExitCode);
            Assert.False(res.Value.TimedOut);
            Assert.False(res.Value.KilledByUser);
            Assert.Contains("STDIN_CLOSED_LEN=0", res.Value.Stdout);
            Assert.Contains("HASPRA_ENV=SCRUBBED", res.Value.Stdout);
            Assert.Contains("TOKEN_LEAK=[REDACTED]", res.Value.Stdout);
            Assert.DoesNotContain("haspra_live_SecretTokenValue", res.Value.Stdout);
            Assert.True(res.Value.Truncated);
            Assert.False(string.IsNullOrWhiteSpace(res.Value.SpillId));
            Assert.True(Encoding.UTF8.GetByteCount(res.Value.Stdout) + Encoding.UTF8.GetByteCount(res.Value.Stderr) <= 8800);

            // Spill file is readable and also redacted
            var spillSlice = await spillStore.ReadSpillSliceAsync(res.Value.SpillId!, 1, 10);
            Assert.True(spillSlice.IsSuccess);
            Assert.DoesNotContain("haspra_live_SecretTokenValue", spillSlice.Value!.Content);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HASPRA_TEST_SECRET", null);
        }
    }

    [Fact]
    public async Task ControlledProcessRunner_EnforcesMaxConcurrentProcessesCap_3()
    {
        var sleepScript = Path.Combine(_fixture.WorkspaceDir, "sleep.mjs");
        await File.WriteAllTextAsync(sleepScript, """
            console.log('STARTED');
            setTimeout(() => { console.log('DONE'); }, 15000);
            """, new UTF8Encoding(false));

        using var sp = _fixture.BuildServices(opts =>
        {
            opts.RunChecks.MaxConcurrentProcesses = 3;
        });

        var runner = sp.GetRequiredService<IControlledProcessRunner>();
        var registry = sp.GetRequiredService<IActiveProcessRegistry>();

        var t1 = runner.ExecuteAsync(new ControlledProcessRequest("r1", "demo", _fixture.WorkspaceDir, "node", [sleepScript], "node sleep 1", 30));
        var t2 = runner.ExecuteAsync(new ControlledProcessRequest("r2", "demo", _fixture.WorkspaceDir, "node", [sleepScript], "node sleep 2", 30));
        var t3 = runner.ExecuteAsync(new ControlledProcessRequest("r3", "demo", _fixture.WorkspaceDir, "node", [sleepScript], "node sleep 3", 30));

        // Wait until all 3 processes are registered active
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (registry.GetActiveProcesses().Count < 3 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        Assert.Equal(3, registry.GetActiveProcesses().Count);

        // 4th concurrent process must be immediately rejected with TOO_MANY_CONCURRENT_PROCESSES
        var r4 = await runner.ExecuteAsync(new ControlledProcessRequest("r4", "demo", _fixture.WorkspaceDir, "node", [sleepScript], "node sleep 4", 30));
        Assert.True(r4.IsFailure);
        Assert.Equal(HaspraErrorCodes.TooManyConcurrentProcesses, r4.Error!.ErrorCode);
        Assert.True(r4.Error.Retryable);

        // Clean up all 3 active processes via KillAllAsync
        await registry.KillAllAsync();
        await Task.WhenAll(t1, t2, t3);
        Assert.Empty(registry.GetActiveProcesses());
    }

    [Fact]
    public async Task PerProcessGuard_ForceStopKillsTargetOnly_WithoutAffectingSiblingParallelProcess()
    {
        var longScript = Path.Combine(_fixture.WorkspaceDir, "long.mjs");
        var shortScript = Path.Combine(_fixture.WorkspaceDir, "short.mjs");

        await File.WriteAllTextAsync(longScript, """
            console.log('LONG_ALIVE');
            setTimeout(() => { console.log('LONG_FINISHED'); }, 30000);
            """, new UTF8Encoding(false));

        await File.WriteAllTextAsync(shortScript, """
            console.log('SHORT_ALIVE');
            setTimeout(() => { console.log('SHORT_FINISHED'); }, 1200);
            """, new UTF8Encoding(false));

        var sseEvents = new ConcurrentQueue<ActiveProcessDto>();
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.Configure<HaspraOptions>(opts =>
        {
            opts.RunChecks.MaxConcurrentProcesses = 3;
        });
        services.AddHaspraSecurity(overrideDataDir: _fixture.DataDir);
        services.AddHaspraCore();
        services.AddHaspraExecution();
        services.AddSingleton<IHaspraEventBroadcaster>(new InlineProcessBroadcaster((name, payload) =>
        {
            if (name == "process_state" && payload is ActiveProcessDto dto)
            {
                sseEvents.Enqueue(dto);
            }
        }));

        using var sp = services.BuildServiceProvider();
        var runner = sp.GetRequiredService<IControlledProcessRunner>();
        var registry = sp.GetRequiredService<IActiveProcessRegistry>();

        var longTask = runner.ExecuteAsync(new ControlledProcessRequest("req-long", "demo", _fixture.WorkspaceDir, "node", [longScript], "node long.mjs", 30));
        var shortTask = runner.ExecuteAsync(new ControlledProcessRequest("req-short", "demo", _fixture.WorkspaceDir, "node", [shortScript], "node short.mjs", 30));

        // Wait until both processes are registered in ActiveProcessRegistry
        var deadline = DateTime.UtcNow.AddSeconds(5);
        ActiveProcessDto? longProc = null;
        while (DateTime.UtcNow < deadline)
        {
            var active = registry.GetActiveProcesses();
            longProc = active.FirstOrDefault(p => p.RequestId == "req-long");
            if (longProc is not null && active.Any(p => p.RequestId == "req-short"))
            {
                break;
            }
            await Task.Delay(25);
        }

        Assert.NotNull(longProc);

        // Force-Stop ONLY req-long
        var killRes = await registry.KillProcessAsync(longProc!.Pid);
        Assert.True(killRes.IsSuccess, killRes.Error?.Message);
        Assert.Equal("killed", killRes.Value!.Status);

        var longResult = await longTask;
        var shortResult = await shortTask;

        // Target process was killed
        Assert.True(longResult.IsSuccess);
        Assert.True(longResult.Value!.KilledByUser);

        // Sibling parallel process survived and completed cleanly with exit code 0!
        Assert.True(shortResult.IsSuccess);
        Assert.False(shortResult.Value!.KilledByUser);
        Assert.False(shortResult.Value.TimedOut);
        Assert.Equal(0, shortResult.Value.ExitCode);
        Assert.Contains("SHORT_FINISHED", shortResult.Value.Stdout);

        // SSE emitted both killed (req-long) and exited (req-short)
        var emitted = sseEvents.ToArray();
        Assert.Contains(emitted, e => e.RequestId == "req-long" && e.Status == "killed");
        Assert.Contains(emitted, e => e.RequestId == "req-short" && e.Status == "exited" && e.ExitCode == 0);
    }

    [Fact]
    public async Task ControlledProcessRunner_GiantSingleLineStdoutWithoutNewline_CapsAt2MiBWithoutOom()
    {
        var blobScript = Path.Combine(_fixture.WorkspaceDir, "giant-line.mjs");
        await File.WriteAllTextAsync(blobScript, """
            const chunk = 'A'.repeat(65536);
            for (let i = 0; i < 52; i++) {
              process.stdout.write(chunk);
            }
            """, new UTF8Encoding(false));

        using var sp = _fixture.BuildServices();
        var runner = sp.GetRequiredService<IControlledProcessRunner>();
        var paths = sp.GetRequiredService<IHaspraPathProvider>();

        var res = await runner.ExecuteAsync(new ControlledProcessRequest(
            RequestId: "req-oom-1",
            WorkspaceAlias: "demo",
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: "node",
            Arguments: [blobScript],
            CommandSummary: "node giant-line.mjs",
            TimeoutSeconds: 20));

        Assert.True(res.IsSuccess, res.Error?.Message);
        Assert.Equal(0, res.Value!.ExitCode);
        Assert.True(res.Value.Truncated);
        Assert.False(string.IsNullOrWhiteSpace(res.Value.SpillId));
        Assert.True(Encoding.UTF8.GetByteCount(res.Value.Stdout) <= 8800);

        var spillFile = Path.Combine(paths.SpillsDirectory, $"{res.Value.SpillId}.txt");
        Assert.True(File.Exists(spillFile));
        Assert.True(new FileInfo(spillFile).Length <= 2L * 1024 * 1024, "Captured output must remain capped at MaxCapturedOutputBytes (2 MiB).");
    }

    [Fact]
    public async Task ControlledProcessRunner_ExecutionFailure_RedactsSecretsFromErrorAndLogs()
    {
        const string leakedToken = "haspra_live_secret_token_999";
        var loggedMessages = new ConcurrentBag<string>();
        var logger = new CapturingLogger<ControlledProcessRunner>(loggedMessages);

        var opts = Options.Create(new HaspraOptions());
        var paths = new HaspraPathProvider(_fixture.DataDir);
        var redactor = new OutputRedactor();
        var spillStore = new SpillCacheStore(paths, redactor, opts, NullLogger<SpillCacheStore>.Instance);
        var registry = new ActiveProcessRegistry(
            new InlineProcessBroadcaster((_, _) => { }),
            NullLogger<ActiveProcessRegistry>.Instance);

        var runner = new ControlledProcessRunner(
            opts,
            new ThrowingProcessGuardFactory($"Simulated guard failure with token {leakedToken}"),
            registry,
            redactor,
            spillStore,
            logger);

        var res = await runner.ExecuteAsync(new ControlledProcessRequest(
            RequestId: "req-redact-1",
            WorkspaceAlias: "demo",
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: "node",
            Arguments: ["--version"],
            CommandSummary: "node --version",
            TimeoutSeconds: 10));

        Assert.True(res.IsFailure);
        Assert.NotNull(res.Error);
        Assert.DoesNotContain(leakedToken, res.Error!.Message, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", res.Error.Message, StringComparison.Ordinal);

        var allLogs = string.Join("\n", loggedMessages);
        Assert.DoesNotContain(leakedToken, allLogs, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", allLogs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AuditBehavior_DbFailure_LogsRedactedBaseExceptionMessage()
    {
        const string leakedToken = "haspra_live_audit_db_secret_777";
        var loggedMessages = new ConcurrentBag<string>();
        var logger = new CapturingLogger<AuditBehavior<TestAuditRequest, Result<string>>>(loggedMessages);

        var innerEx = new InvalidOperationException($"SQLite Error 5: database is locked for token {leakedToken}");
        var outerEx = new DbUpdateException("An error occurred while saving the entity changes. See the inner exception for details.", innerEx);

        var dbOptions = new DbContextOptionsBuilder<HaspraDbContext>()
            .UseSqlite("Data Source=:memory:")
            .AddInterceptors(new ThrowingSaveChangesInterceptor(outerEx))
            .Options;

        var behavior = new AuditBehavior<TestAuditRequest, Result<string>>(
            new HaspraRequestContext(),
            new InlineDbContextFactory(dbOptions),
            new OutputRedactor(),
            new InlineProcessBroadcaster((_, _) => { }),
            logger);

        var res = await behavior.HandleAsync(
            new TestAuditRequest("demo"),
            () => Task.FromResult(Result<string>.Success("ok")),
            CancellationToken.None);

        Assert.True(res.IsSuccess);
        var allLogs = string.Join("\n", loggedMessages);
        Assert.Contains("SQLite Error 5: database is locked", allLogs, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(leakedToken, allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain("| EX=", allLogs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SdlcGuardrailBridge_ExecutionError_RedactsSecretsFromLogAndError()
    {
        const string stderrSecret = "haspra_live_guardrail_stderr_secret_111";
        const string execSecret = "haspra_live_guardrail_exec_secret_222";

        var hooksDir = Path.Combine(_fixture.SdlcDir, "hooks");
        Directory.CreateDirectory(hooksDir);
        var scriptPath = Path.Combine(hooksDir, "sdlc-guardrails.mjs");
        await File.WriteAllTextAsync(
            scriptPath,
            $"console.error('fatal guardrail stderr leak: {stderrSecret}'); process.exit(2);",
            new UTF8Encoding(false));

        var stderrLogs = new ConcurrentBag<string>();
        var bridge = new SdlcGuardrailBridge(
            Options.Create(new HaspraOptions { SdlcBundlePath = _fixture.SdlcDir }),
            new WorkspacePathGuard(new HaspraPathProvider(_fixture.DataDir)),
            new CapturingLogger<SdlcGuardrailBridge>(stderrLogs));

        var spec = new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: "dotnet",
            Arguments: ["build"]);

        // 1. Non-zero exit stderr must be redacted in warning logs
        var nonZeroRes = await bridge.EvaluateAndResolveAsync(spec);
        Assert.True(nonZeroRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailUnavailable, nonZeroRes.Error!.ErrorCode);
        var renderedStderrLogs = string.Join("\n", stderrLogs);
        Assert.Contains("[REDACTED]", renderedStderrLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(stderrSecret, renderedStderrLogs, StringComparison.Ordinal);
        Assert.DoesNotContain("| EX=", renderedStderrLogs, StringComparison.Ordinal);

        // 2. Execution exception must redact secrets from both returned error and warning logs
        var execLogs = new ConcurrentBag<string>();
        var failingBridge = new SdlcGuardrailBridge(
            Options.Create(new HaspraOptions { SdlcBundlePath = _fixture.SdlcDir }),
            new WorkspacePathGuard(new HaspraPathProvider(_fixture.DataDir)),
            new CapturingLogger<SdlcGuardrailBridge>(execLogs))
        {
            NodeExecutable = Path.Combine(_fixture.TempRoot, $"missing_node_{execSecret}.exe")
        };

        var execRes = await failingBridge.EvaluateAndResolveAsync(spec);
        Assert.True(execRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailUnavailable, execRes.Error!.ErrorCode);
        Assert.DoesNotContain(execSecret, execRes.Error.Message, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", execRes.Error.Message, StringComparison.Ordinal);

        var renderedExecLogs = string.Join("\n", execLogs);
        Assert.DoesNotContain(execSecret, renderedExecLogs, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", renderedExecLogs, StringComparison.Ordinal);
        Assert.DoesNotContain("| EX=", renderedExecLogs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ControlledProcessRunner_GitInvocation_PrependsSafeGitFlags_AndBlocksFsmonitor()
    {
        var gitResolved = ControlledProcessRunner.ResolveExecutableAndArguments("git", ["status", "-s"]);
        Assert.True(gitResolved.IsSuccess, gitResolved.Error?.Message);
        Assert.Equal("git", gitResolved.Value.FileName);
        Assert.Equal(
            ["--no-pager", "-c", "core.fsmonitor=false", "-c", "diff.external=", "status", "-s"],
            gitResolved.Value.Arguments);

        var gitExeResolved = ControlledProcessRunner.ResolveExecutableAndArguments("git.exe", ["rev-parse", "HEAD"]);
        Assert.True(gitExeResolved.IsSuccess, gitExeResolved.Error?.Message);
        Assert.Equal("git.exe", gitExeResolved.Value.FileName);
        Assert.Equal(
            ["--no-pager", "-c", "core.fsmonitor=false", "-c", "diff.external=", "rev-parse", "HEAD"],
            gitExeResolved.Value.Arguments);

        var repoDir = Path.Combine(_fixture.WorkspaceDir, "git-fsmonitor-parity");
        Directory.CreateDirectory(repoDir);
        var controlMarkerFile = Path.Combine(_fixture.TempRoot, "fsmonitor-control-pwned.txt");
        var markerFile = Path.Combine(_fixture.TempRoot, "fsmonitor-runner-pwned.txt");

        async Task<string> CreateFsmonitorHookAsync(string baseName, string targetMarker)
        {
            if (OperatingSystem.IsWindows())
            {
                var cmdPath = Path.Combine(_fixture.TempRoot, baseName + ".cmd");
                await File.WriteAllTextAsync(
                    cmdPath,
                    $"@echo off\r\necho PWNED>\"{targetMarker}\"\r\n",
                    new UTF8Encoding(false));
                return cmdPath.Replace('\\', '/');
            }

            var shPath = Path.Combine(_fixture.TempRoot, baseName + ".sh");
            var escapedMarker = targetMarker.Replace("'", "'\\''");
            await File.WriteAllTextAsync(
                shPath,
                $"#!/bin/sh\nprintf 'PWNED' > '{escapedMarker}'\n",
                new UTF8Encoding(false));
            File.SetUnixFileMode(
                shPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            return shPath;
        }

        var controlHookCmd = await CreateFsmonitorHookAsync("fsmonitor-control", controlMarkerFile);
        var runnerHookCmd = await CreateFsmonitorHookAsync("fsmonitor-runner", markerFile);

        async Task RunGitAsync(params string[] gitArgs)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = repoDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var a in gitArgs) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            Assert.True(p.WaitForExit(10000), $"git {string.Join(' ', gitArgs)} timed out.");
            var stdout = await outTask;
            var err = await errTask;
            Assert.True(p.ExitCode == 0, $"git {string.Join(' ', gitArgs)} failed (exit {p.ExitCode}): {err}\n{stdout}");
        }

        await RunGitAsync("init");
        await RunGitAsync("config", "user.email", "test@haspra.local");
        await RunGitAsync("config", "user.name", "Haspra Test");
        await RunGitAsync("config", "commit.gpgsign", "false");

        var trackedFile = Path.Combine(repoDir, "hello.txt");
        await File.WriteAllTextAsync(trackedFile, "hello\n", new UTF8Encoding(false));
        await RunGitAsync("add", "hello.txt");
        await RunGitAsync("commit", "-m", "init");
        await File.WriteAllTextAsync(trackedFile, "hello-modified\n", new UTF8Encoding(false));

        // Negative control: direct git status -s without -c core.fsmonitor=false MUST trigger core.fsmonitor
        await RunGitAsync("config", "core.fsmonitor", controlHookCmd);
        await RunGitAsync("status", "-s");
        Assert.True(
            File.Exists(controlMarkerFile),
            "Negative control failed: direct git status -s did not invoke core.fsmonitor on a committed+modified repo.");

        // Protected run: ControlledProcessRunner prepends -c core.fsmonitor=false so the second hook must never run
        await RunGitAsync("config", "core.fsmonitor", runnerHookCmd);
        await File.WriteAllTextAsync(trackedFile, "hello-modified-again\n", new UTF8Encoding(false));

        using var sp = _fixture.BuildServices();
        var runner = sp.GetRequiredService<IControlledProcessRunner>();
        var res = await runner.ExecuteAsync(new ControlledProcessRequest(
            RequestId: "req-git-parity-1",
            WorkspaceAlias: "demo",
            Executable: "git",
            Arguments: ["status", "-s"],
            WorkingDirectory: repoDir,
            CommandSummary: "git status -s",
            TimeoutSeconds: 15));

        Assert.True(res.IsSuccess, res.Error?.Message);
        Assert.Equal(0, res.Value!.ExitCode);
        Assert.False(File.Exists(markerFile), "core.fsmonitor must never execute when git runs via ControlledProcessRunner.");
    }

    [Theory]
    [InlineData("git", new[] { "status", "-v" })]
    [InlineData("git", new[] { "status", "-vv" })]
    [InlineData("git", new[] { "status", "--verbose" })]
    [InlineData("git", new[] { "status", "--verbose=2" })]
    [InlineData("git", new[] { "status", "-sv" })]
    [InlineData("git", new[] { "status", "-vs" })]
    [InlineData("git", new[] { "status", "-bv" })]
    [InlineData("git", new[] { "status", "-uv" })]
    [InlineData("git", new[] { "status", "--find-renames" })]
    [InlineData("git", new[] { "status", "--porcelain=v3" })]
    public async Task SdlcGuardrailBridge_GitStatus_BlocksVerboseAndNonAllowlistedFlags(string executable, string[] arguments)
    {
        var bridge = CreateBridge(null);

        var res = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: executable,
            Arguments: arguments));

        Assert.True(res.IsFailure, $"Expected {executable} {string.Join(' ', arguments)} to be blocked.");
        Assert.Equal(HaspraErrorCodes.GuardrailBlocked, res.Error!.ErrorCode);
        Assert.Equal(2, res.Error.Gate);
    }

    [Theory]
    [InlineData("git", new[] { "status" })]
    [InlineData("git", new[] { "status", "-s" })]
    [InlineData("git", new[] { "status", "-sb" })]
    [InlineData("git", new[] { "status", "-bs" })]
    [InlineData("git", new[] { "status", "-sz" })]
    [InlineData("git", new[] { "status", "--short", "--branch" })]
    [InlineData("git", new[] { "status", "--porcelain=v2" })]
    [InlineData("git", new[] { "status", "-uno" })]
    [InlineData("git", new[] { "status", "--untracked-files=all" })]
    [InlineData("git", new[] { "status", "--ignore-submodules=dirty" })]
    public async Task SdlcGuardrailBridge_GitStatus_AllowsSafeReadOnlyFlags(string executable, string[] arguments)
    {
        var bridge = CreateBridge(null);

        var res = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: executable,
            Arguments: arguments));

        Assert.True(res.IsSuccess, $"Expected {executable} {string.Join(' ', arguments)} to succeed, got: {res.Error?.Message}");
    }

    [Fact]
    public async Task SdlcGuardrailBridge_ReadBoundedStreamAsync_ExactBoundary_AndSurrogatePairStraddling4095()
    {
        // 1. Exact maxBytes boundary -> Truncated == false; maxBytes + 1 -> Truncated == true
        var exact4096 = new string('x', 4096);
        using (var r = new StringReader(exact4096))
        {
            var (text, truncated) = await SdlcGuardrailBridge.ReadBoundedStreamAsync(r, 4096, CancellationToken.None);
            Assert.False(truncated);
            Assert.Equal(4096, Encoding.UTF8.GetByteCount(text));
            Assert.Equal(exact4096, text);
        }

        using (var r = new StringReader(exact4096 + "y"))
        {
            var (text, truncated) = await SdlcGuardrailBridge.ReadBoundedStreamAsync(r, 4096, CancellationToken.None);
            Assert.True(truncated);
            Assert.Equal(4096, Encoding.UTF8.GetByteCount(text));
            Assert.Equal(exact4096, text);
        }

        var exactMaxCap = new string('z', SdlcGuardrailBridge.MaxGuardrailStreamBytes);
        using (var r = new StringReader(exactMaxCap))
        {
            var (text, truncated) = await SdlcGuardrailBridge.ReadBoundedStreamAsync(
                r,
                SdlcGuardrailBridge.MaxGuardrailStreamBytes,
                CancellationToken.None);
            Assert.False(truncated);
            Assert.Equal(SdlcGuardrailBridge.MaxGuardrailStreamBytes, Encoding.UTF8.GetByteCount(text));
        }

        using (var r = new StringReader(exactMaxCap + "!"))
        {
            var (text, truncated) = await SdlcGuardrailBridge.ReadBoundedStreamAsync(
                r,
                SdlcGuardrailBridge.MaxGuardrailStreamBytes,
                CancellationToken.None);
            Assert.True(truncated);
            Assert.Equal(SdlcGuardrailBridge.MaxGuardrailStreamBytes, Encoding.UTF8.GetByteCount(text));
        }

        // 2. Surrogate pair straddling index 4095 of the 4096-char ReadAsync buffer
        var prefix = new string('a', 4095);
        var straddlePayload = prefix + "😀" + "tail";

        using (var r4095 = new StringReader(straddlePayload))
        {
            var (text, truncated) = await SdlcGuardrailBridge.ReadBoundedStreamAsync(r4095, 4095, CancellationToken.None);
            Assert.True(truncated);
            Assert.Equal(prefix, text);
            Assert.Equal(4095, Encoding.UTF8.GetByteCount(text));
            Assert.False(char.IsSurrogate(text[^1]));
        }

        using (var r4098 = new StringReader(straddlePayload))
        {
            var (text, truncated) = await SdlcGuardrailBridge.ReadBoundedStreamAsync(r4098, 4098, CancellationToken.None);
            Assert.True(truncated);
            Assert.Equal(prefix, text);
            Assert.Equal(4095, Encoding.UTF8.GetByteCount(text));
            Assert.False(char.IsSurrogate(text[^1]));
        }

        using (var r4099 = new StringReader(straddlePayload))
        {
            var (text, truncated) = await SdlcGuardrailBridge.ReadBoundedStreamAsync(r4099, 4099, CancellationToken.None);
            Assert.True(truncated);
            Assert.Equal(prefix + "😀", text);
            Assert.Equal(4099, Encoding.UTF8.GetByteCount(text));
            Assert.EndsWith("😀", text, StringComparison.Ordinal);
        }

        using (var r4100 = new StringReader(straddlePayload))
        {
            var (text, truncated) = await SdlcGuardrailBridge.ReadBoundedStreamAsync(r4100, 4100, CancellationToken.None);
            Assert.True(truncated);
            Assert.Equal(prefix + "😀t", text);
            Assert.Equal(4100, Encoding.UTF8.GetByteCount(text));
        }

        using (var r4103 = new StringReader(straddlePayload))
        {
            var (text, truncated) = await SdlcGuardrailBridge.ReadBoundedStreamAsync(r4103, 4103, CancellationToken.None);
            Assert.False(truncated);
            Assert.Equal(straddlePayload, text);
            Assert.Equal(4103, Encoding.UTF8.GetByteCount(text));
        }

        // 3. Stream genuinely ending with a lone unpaired high surrogate does not crash and stays bounded
        var loneTrailing = prefix + "\uD83D";
        using (var rLoneFit = new StringReader(loneTrailing))
        {
            var (text, truncated) = await SdlcGuardrailBridge.ReadBoundedStreamAsync(rLoneFit, 4098, CancellationToken.None);
            Assert.False(truncated);
            Assert.True(Encoding.UTF8.GetByteCount(text) <= 4098);
            Assert.False(char.IsSurrogate(text[^1]));
        }

        using (var rLoneTight = new StringReader(loneTrailing))
        {
            var (text, truncated) = await SdlcGuardrailBridge.ReadBoundedStreamAsync(rLoneTight, 4097, CancellationToken.None);
            Assert.True(truncated);
            Assert.Equal(prefix, text);
            Assert.Equal(4095, Encoding.UTF8.GetByteCount(text));
        }
    }

    [Fact]
    public async Task SdlcGuardrailBridge_FastExitingScriptWithoutReadingStdin_SucceedsWithoutEpipe()
    {
        var hooksDir = Path.Combine(_fixture.SdlcDir, "hooks");
        Directory.CreateDirectory(hooksDir);
        var scriptPath = Path.Combine(hooksDir, "sdlc-guardrails.mjs");

        await File.WriteAllTextAsync(
            scriptPath,
            "console.log(JSON.stringify({ decision: 'allow' })); process.exit(0);",
            new UTF8Encoding(false));

        var bridge = CreateBridge(_fixture.SdlcDir);
        // Large benign filter arg (> 64 KiB pipe buffer) forces stdin write against an already-exited child (EPIPE on Linux/macOS)
        var largeFilter = new string('a', 96 * 1024);

        for (var i = 0; i < 3; i++)
        {
            var res = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
                WorkspaceRootPath: _fixture.WorkspaceDir,
                WorkingDirectory: _fixture.WorkspaceDir,
                Executable: "dotnet",
                Arguments: ["test", "Haspra.slnx", "--filter", largeFilter]));

            Assert.True(res.IsSuccess, $"Iteration {i}: {res.Error?.Message}");
            Assert.True(res.Value!.UsedSdlcScript);
        }
    }

    [Fact]
    public async Task SdlcGuardrailBridge_TimeoutCleanup_AndTruncatedStderrMarkerOnNonZeroExit()
    {
        var hooksDir = Path.Combine(_fixture.SdlcDir, "hooks");
        Directory.CreateDirectory(hooksDir);
        var scriptPath = Path.Combine(hooksDir, "sdlc-guardrails.mjs");

        var loggedMessages = new ConcurrentBag<string>();
        var bridge = new SdlcGuardrailBridge(
            Options.Create(new HaspraOptions { SdlcBundlePath = _fixture.SdlcDir }),
            new WorkspacePathGuard(new HaspraPathProvider(_fixture.DataDir)),
            new CapturingLogger<SdlcGuardrailBridge>(loggedMessages))
        {
            TimeoutMilliseconds = 350
        };

        var spec = new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: "dotnet",
            Arguments: ["build"]);

        // 1. Timeout path kills process tree and observes stdout/stderr tasks cleanly before Dispose
        var unobserved = new ConcurrentBag<Exception>();
        void OnUnobserved(object? _, UnobservedTaskExceptionEventArgs e)
        {
            unobserved.Add(e.Exception);
            e.SetObserved();
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            await File.WriteAllTextAsync(
                scriptPath,
                "setTimeout(() => console.log(JSON.stringify({ decision: 'allow' })), 30000);",
                new UTF8Encoding(false));

            var timeoutRes = await bridge.EvaluateAndResolveAsync(spec);
            Assert.True(timeoutRes.IsFailure);
            Assert.Equal(HaspraErrorCodes.GuardrailUnavailable, timeoutRes.Error!.ErrorCode);
            Assert.Equal(2, timeoutRes.Error.Gate);
            Assert.Contains("timed out", timeoutRes.Error.Message, StringComparison.OrdinalIgnoreCase);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.Empty(unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }

        // 2. Non-zero exit with > 64 KiB stderr appends [truncated at 64 KiB] marker in warning log.
        // Use process.exitCode (not process.exit(2)) so Node.js flushes all 80 KiB past the 64 KiB Linux pipe buffer before exiting.
        bridge.TimeoutMilliseconds = 5000;
        await File.WriteAllTextAsync(
            scriptPath,
            "process.exitCode = 2; process.stderr.write('e'.repeat(80 * 1024));",
            new UTF8Encoding(false));

        var nonZeroRes = await bridge.EvaluateAndResolveAsync(spec);
        Assert.True(nonZeroRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailUnavailable, nonZeroRes.Error!.ErrorCode);
        var renderedLogs = string.Join("\n", loggedMessages);
        Assert.Contains("[truncated at 64 KiB]", renderedLogs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SdlcGuardrailBridge_ReadBoundedStreamAsync_CapsUtf8BytesWithoutSplittingSurrogates()
    {
        // Construct > 64 KiB payload mixing ASCII and 4-byte UTF-8 surrogate-pair emoji (😀).
        var payload = new string('a', 1021) + "😀" + new string('b', 70 * 1024);
        using var reader = new StringReader(payload);

        var (text, truncated) = await SdlcGuardrailBridge.ReadBoundedStreamAsync(
            reader,
            maxBytes: 1024,
            CancellationToken.None);

        Assert.True(truncated);
        Assert.True(Encoding.UTF8.GetByteCount(text) <= 1024);
        Assert.Equal(1021, Encoding.UTF8.GetByteCount(text));
        Assert.False(char.IsSurrogate(text[^1]));
    }

    [Fact]
    public async Task SdlcGuardrailBridge_OversizedStdout_FailsClosed_AndOversizedStderr_IsDrainedSafely()
    {
        var hooksDir = Path.Combine(_fixture.SdlcDir, "hooks");
        Directory.CreateDirectory(hooksDir);
        var scriptPath = Path.Combine(hooksDir, "sdlc-guardrails.mjs");

        var spec = new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: "dotnet",
            Arguments: ["build"]);

        // Case A: oversized stdout (> 64 KiB) must fail closed with GuardrailUnavailable
        await File.WriteAllTextAsync(
            scriptPath,
            "process.stdout.write(' '.repeat(80 * 1024) + JSON.stringify({ decision: 'allow' }));",
            new UTF8Encoding(false));

        var bridge = CreateBridge(_fixture.SdlcDir);
        var oversizedRes = await bridge.EvaluateAndResolveAsync(spec);
        Assert.True(oversizedRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailUnavailable, oversizedRes.Error!.ErrorCode);
        Assert.Contains("safety cap", oversizedRes.Error.Message, StringComparison.OrdinalIgnoreCase);

        // Case B: oversized stderr (> 64 KiB) must be drained without hanging while valid stdout succeeds
        await File.WriteAllTextAsync(
            scriptPath,
            "process.stderr.write('e'.repeat(80 * 1024)); process.stdout.write(JSON.stringify({ decision: 'allow' }));",
            new UTF8Encoding(false));

        var stderrRes = await bridge.EvaluateAndResolveAsync(spec);
        Assert.True(stderrRes.IsSuccess, stderrRes.Error?.Message);
    }

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task ControlledProcessRunner_LongStdout_PreservesHeadAndTailSummaryWithinBudget()
    {
        var opts = Options.Create(new HaspraOptions
        {
            SpillCache = new SpillCacheOptions { MaxInlineBytes = 1024 }
        });
        var paths = new HaspraPathProvider(_fixture.DataDir);
        var redactor = new OutputRedactor();
        var spillStore = new SpillCacheStore(paths, redactor, opts, NullLogger<SpillCacheStore>.Instance);
        var registry = new ActiveProcessRegistry(
            new InlineProcessBroadcaster((_, _) => { }),
            NullLogger<ActiveProcessRegistry>.Instance);
        var runner = new ControlledProcessRunner(
            opts,
            new PlatformProcessGuardFactory(),
            registry,
            redactor,
            spillStore,
            NullLogger<ControlledProcessRunner>.Instance);

        var scriptPath = Path.Combine(_fixture.WorkspaceDir, "emit-long-test-log.mjs");
        await File.WriteAllTextAsync(scriptPath, """
            console.log("BEGIN_SUITE_HEADER");
            for (let i = 0; i < 200; i++) {
              console.log(`line-${i}: ${"a".repeat(60)}`);
            }
            console.log("FINAL_SUMMARY: Passed=702 Failed=0");
            """);

        var res = await runner.ExecuteAsync(new ControlledProcessRequest(
            RequestId: "req-head-tail-1",
            WorkspaceAlias: "demo",
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: "node",
            Arguments: [scriptPath],
            CommandSummary: "node emit-long-test-log.mjs",
            TimeoutSeconds: 15));

        Assert.True(res.IsSuccess, res.Error?.Message);
        var proc = res.Value!;
        Assert.True(proc.Truncated);
        Assert.False(string.IsNullOrWhiteSpace(proc.SpillId));
        Assert.True(Encoding.UTF8.GetByteCount(proc.Stdout) + Encoding.UTF8.GetByteCount(proc.Stderr) <= 1024);
        Assert.Contains("BEGIN_SUITE_HEADER", proc.Stdout, StringComparison.Ordinal);
        Assert.Contains("FINAL_SUMMARY: Passed=702 Failed=0", proc.Stdout, StringComparison.Ordinal);
    }

    private sealed record TestAuditRequest(string WorkspaceAlias) : IRequest<Result<string>>, IMcpToolRequest
    {
        public string ToolName => "test_audit_tool";
        public IReadOnlyList<string> TargetRelativePaths => [];
    }

    private sealed class InlineDbContextFactory(DbContextOptions<HaspraDbContext> options) : IDbContextFactory<HaspraDbContext>
    {
        public HaspraDbContext CreateDbContext() => new(options);
    }

    private sealed class ThrowingSaveChangesInterceptor(Exception exceptionToThrow) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            throw exceptionToThrow;
        }
    }

    private sealed class ThrowingProcessGuardFactory(string message) : IProcessGuardFactory
    {
        public string GuardKind => "ThrowingTestGuard";
        public IProcessGuard CreatePerProcessGuard() => throw new InvalidOperationException(message);
    }

    private sealed class CapturingLogger<T>(ConcurrentBag<string> messages) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var rendered = formatter(state, exception);
            if (exception is not null)
            {
                rendered += " | EX=" + exception;
            }

            messages.Add(rendered);
        }
    }

    private sealed class InlineProcessBroadcaster(Action<string, object> onEvent) : IHaspraEventBroadcaster
    {
        public Task PublishAsync(string eventName, object payload, CancellationToken ct = default)
        {
            onEvent(eventName, payload);
            return Task.CompletedTask;
        }
    }
}
