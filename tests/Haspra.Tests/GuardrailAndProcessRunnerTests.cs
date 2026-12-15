using System.Collections.Concurrent;
using System.Text;
using Haspra.Core;
using Haspra.Core.Common;
using Haspra.Execution;
using Haspra.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Haspra.Tests;

public sealed class GuardrailAndProcessRunnerTests : IDisposable
{
    private readonly TestWorkspaceFixture _fixture = new();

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
            if (cmd.includes('ef database update')) {
              console.log(JSON.stringify({ decision: 'deny', reason: '[SDLC Guardrail] Code-first DB migration blocked' }));
            } else {
              console.log(JSON.stringify({ decision: 'allow' }));
            }
            """, new UTF8Encoding(false));

        var opts = Options.Create(new HaspraOptions { SdlcBundlePath = _fixture.SdlcDir });
        var bridge = new SdlcGuardrailBridge(opts, NullLogger<SdlcGuardrailBridge>.Instance);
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
            Arguments: ["ef", "database", "update"]));
        Assert.True(denyRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailBlocked, denyRes.Error!.ErrorCode);
        Assert.Contains("Code-first DB migration blocked", denyRes.Error.Message);
    }

    [Fact]
    public async Task SdlcGuardrailBridge_FailClosed_OnTimeout_NonZeroExit_MalformedJson_AndMissingScript()
    {
        var hooksDir = Path.Combine(_fixture.SdlcDir, "hooks");
        Directory.CreateDirectory(hooksDir);
        var scriptPath = Path.Combine(hooksDir, "sdlc-guardrails.mjs");

        var opts = Options.Create(new HaspraOptions { SdlcBundlePath = _fixture.SdlcDir });
        var bridge = new SdlcGuardrailBridge(opts, NullLogger<SdlcGuardrailBridge>.Instance)
        {
            TimeoutMilliseconds = 600
        };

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

        var opts = Options.Create(new HaspraOptions { SdlcBundlePath = _fixture.SdlcDir });
        var bridge = new SdlcGuardrailBridge(opts, NullLogger<SdlcGuardrailBridge>.Instance);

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
        Assert.Contains("--strict", res.Value.ResolvedArguments);
        Assert.Contains("--skip-security", res.Value.ResolvedArguments);

        // Forbidden preset flag rejected
        var badFlag = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Preset: "verify_gate",
            PresetFlags: ["--eval"]));
        Assert.True(badFlag.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailBlocked, badFlag.Error!.ErrorCode);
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
    [InlineData("powershell", new[] { "-Command", "dir" })]
    [InlineData("cmd", new[] { "/c", "dir" })]
    public async Task SdlcGuardrailBridge_StaticAntiBypass_BlocksDangerousInvocationsEvenInSilentSkip(
        string executable,
        string[] arguments)
    {
        var opts = Options.Create(new HaspraOptions { SdlcBundlePath = null });
        var bridge = new SdlcGuardrailBridge(opts, NullLogger<SdlcGuardrailBridge>.Instance);
        Assert.Equal("SilentSkip", bridge.GuardrailStatus);

        var res = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: _fixture.WorkspaceDir,
            WorkingDirectory: _fixture.WorkspaceDir,
            Executable: executable,
            Arguments: arguments));

        Assert.True(res.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailBlocked, res.Error!.ErrorCode);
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

    public void Dispose() => _fixture.Dispose();

    private sealed class InlineProcessBroadcaster(Action<string, object> onEvent) : IHaspraEventBroadcaster
    {
        public Task PublishAsync(string eventName, object payload, CancellationToken ct = default)
        {
            onEvent(eventName, payload);
            return Task.CompletedTask;
        }
    }
}
