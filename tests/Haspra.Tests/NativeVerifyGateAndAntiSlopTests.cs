using System.Text;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Haspra.Core.Features.Approvals;
using Haspra.Core.Features.McpTools;
using Haspra.Execution;
using Haspra.Host.Services;
using Haspra.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Haspra.Tests;

public sealed class NativeVerifyGateAndAntiSlopTests : IDisposable
{
    private readonly string _tempRoot;

    public NativeVerifyGateAndAntiSlopTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"haspra-pr2-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup locks on Windows
        }
    }

    [Fact]
    public async Task SdlcGuardrailBridge_BuiltInMode_ResolvesNativeVerifyGate_AndValidatesFlags()
    {
        var dataDir = Path.Combine(_tempRoot, "data-bridge");
        var cacheDir = Path.Combine(_tempRoot, "cache-bridge");
        var wsDir = Path.Combine(_tempRoot, "ws-bridge");
        Directory.CreateDirectory(wsDir);

        var paths = new HaspraPathProvider(dataDir, cacheDir);
        var pathGuard = new WorkspacePathGuard(paths);
        var redactor = new OutputRedactor();

        var opts = Options.Create(new HaspraOptions
        {
            SdlcBundlePath = null,
            UseBuiltInSdlcPack = true
        });
        using var store = new SdlcBundleConfigStore(opts, paths, redactor, NullLogger<SdlcBundleConfigStore>.Instance);
        var bridge = new SdlcGuardrailBridge(opts, pathGuard, NullLogger<SdlcGuardrailBridge>.Instance, store, redactor);
        bridge.NodeExecutable = "nonexistent-node-binary";

        // 1. Valid native verify_gate with allowed flags
        var okRes = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: wsDir,
            WorkingDirectory: wsDir,
            Preset: "verify_gate",
            PresetFlags: ["--skip-security", "--strict"]));

        Assert.True(okRes.IsSuccess, okRes.Error?.Message);
        Assert.True(okRes.Value!.UseNativeVerifyGate);
        Assert.False(okRes.Value.UsedSdlcScript);
        Assert.Contains("preset:verify_gate", okRes.Value.RulesChecked);
        Assert.Contains("verify_gate:native", okRes.Value.RulesChecked);
        Assert.Contains("verify_gate:no_custom_commands", okRes.Value.RulesChecked);
        Assert.Contains("builtin-sdlc-guardrails", okRes.Value.RulesChecked);
        Assert.Contains("--skip-security", okRes.Value.ResolvedArguments);
        Assert.Contains("--strict", okRes.Value.ResolvedArguments);

        // 2. Forbidden presetFlag is blocked at Gate 2
        var badFlagRes = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: wsDir,
            WorkingDirectory: wsDir,
            Preset: "verify_gate",
            PresetFlags: ["--allow-custom-commands"]));

        Assert.True(badFlagRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailBlocked, badFlagRes.Error!.ErrorCode);
        Assert.Equal(2, badFlagRes.Error.Gate);

        // 3. SilentSkip (Option 1A legacy null) still rejects verify_gate with GUARDRAIL_UNAVAILABLE
        await store.SetPreferenceAsync(null, useBuiltInSdlcPack: null);
        var silentRes = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: wsDir,
            WorkingDirectory: wsDir,
            Preset: "verify_gate"));

        Assert.True(silentRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.GuardrailUnavailable, silentRes.Error!.ErrorCode);
    }

    [Fact]
    public async Task LoadSdlcContext_BuiltInCatalog_ReportsHasVerifyGateTrue()
    {
        var dataDir = Path.Combine(_tempRoot, "data-catalog");
        var cacheDir = Path.Combine(_tempRoot, "cache-catalog");
        var paths = new HaspraPathProvider(dataDir, cacheDir);
        var pathGuard = new WorkspacePathGuard(paths);
        var redactor = new OutputRedactor();
        var embeddedPack = new EmbeddedSdlcPackProvider();
        var opts = Options.Create(new HaspraOptions { SdlcBundlePath = null, UseBuiltInSdlcPack = true });
        var spill = new SpillCacheStore(paths, redactor, opts, NullLogger<SpillCacheStore>.Instance);
        using var store = new SdlcBundleConfigStore(opts, paths, redactor, NullLogger<SdlcBundleConfigStore>.Instance);

        var handler = new LoadSdlcContextHandler(opts, pathGuard, spill, redactor, store, embeddedPack);
        var res = await handler.HandleAsync(new LoadSdlcContextQuery("catalog"));

        Assert.True(res.IsSuccess, res.Error?.Message);
        Assert.Equal("catalog", res.Value!.Status);
        Assert.Equal("builtin", res.Value.Source);
        Assert.True(res.Value.HasVerifyGate);
    }

    [Fact]
    public void DiffAntiSlopScanner_DetectsPositiveFindings_AndIgnoresDeletedCommentedAndTestLines()
    {
        var diff = """
            diff --git a/src/app.ts b/src/app.ts
            --- a/src/app.ts
            +++ b/src/app.ts
            @@ -10,4 +10,8 @@ export function run() {
            -  console.log("removed debug line");
               const ok = 1;
            +  console.log("stray debug");
            +  // console.log("commented debug ignored");
            +  debugger;
            +  try { work(); } catch (e) { }
            +  try { work(); } catch { /* intentional */ }
            diff --git a/src/Service.cs b/src/Service.cs
            --- a/src/Service.cs
            +++ b/src/Service.cs
            @@ -1,2 +1,5 @@
            +using System.Diagnostics;
            +Debugger.Break();
            +try { Foo(); } catch { }
            +var localDoc = "file:///d:/project/readme.md";
            +var userPath = @"C:\Users\alice\secrets\key.txt";
            diff --git a/tests/ServiceTests.cs b/tests/ServiceTests.cs
            --- a/tests/ServiceTests.cs
            +++ b/tests/ServiceTests.cs
            @@ -1,1 +1,4 @@
            +Debugger.Break();
            +var fixtureUri = "file:///d:/test/fixture.md";
            +var fixtureHome = "/home/tester/work";
            diff --git a/package-lock.json b/package-lock.json
            --- a/package-lock.json
            +++ b/package-lock.json
            @@ -1,1 +1,2 @@
            +"resolved": "file:///local/tarball.tgz"
            """;

        var report = DiffAntiSlopScanner.ScanDiffText(diff, isGitRepository: true);

        Assert.True(report.IsGitRepository);
        Assert.Equal(3, report.FilesScanned); // src/app.ts, src/Service.cs, tests/ServiceTests.cs (package-lock.json skipped)
        Assert.Equal(1, report.ErrorCount);
        Assert.Equal(6, report.WarningCount);

        Assert.Contains(report.Findings, f => f.Rule == "debug-statement" && f.FilePath == "src/app.ts" && f.LineNumber == 11);
        Assert.Contains(report.Findings, f => f.Rule == "debug-statement" && f.FilePath == "src/app.ts" && f.LineNumber == 13);
        Assert.Contains(report.Findings, f => f.Rule == "empty-catch" && f.FilePath == "src/app.ts" && f.LineNumber == 14);
        Assert.Contains(report.Findings, f => f.Rule == "debug-statement" && f.FilePath == "src/Service.cs" && f.LineNumber == 2);
        Assert.Contains(report.Findings, f => f.Rule == "empty-catch" && f.FilePath == "src/Service.cs" && f.LineNumber == 3);
        Assert.Contains(report.Findings, f => f.Rule == "local-file-uri" && f.Severity == "ERROR" && f.FilePath == "src/Service.cs" && f.LineNumber == 4);
        Assert.Contains(report.Findings, f => f.Rule == "local-home-path" && f.Severity == "WARNING" && f.FilePath == "src/Service.cs" && f.LineNumber == 5);

        // Ensure test files and commented lines produced zero findings
        Assert.DoesNotContain(report.Findings, f => f.FilePath == "tests/ServiceTests.cs");
        Assert.DoesNotContain(report.Findings, f => f.Snippet.Contains("commented debug", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Findings, f => f.Snippet.Contains("intentional", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Findings, f => f.Snippet.Contains("removed debug", StringComparison.Ordinal));
    }

    [Fact]
    public void DiffAntiSlopScanner_DetectsObjectiveDefectsAndUnsafeTsCast_WithoutBreakingLongLines()
    {
        var longCleanLine = "+" + new string('a', 5000);
        var diff = $"""
            diff --git a/src/page.svelte b/src/page.svelte
            --- a/src/page.svelte
            +++ b/src/page.svelte
            @@ -1,1 +1,7 @@
            +Sure, here is the updated component:
            +// ... existing code ...
            +<a href="javascript:void(0)">Click</a>
            +const data = raw as unknown as MyDto;
            +const other = raw as any as OtherDto;
            {longCleanLine}
            diff --git a/docs/guide.md b/docs/guide.md
            --- a/docs/guide.md
            +++ b/docs/guide.md
            @@ -1,1 +1,2 @@
            +See [broken link]() for details.
            """;

        var report = DiffAntiSlopScanner.ScanDiffText(diff, isGitRepository: true);
        Assert.Equal(4, report.ErrorCount);
        Assert.Equal(2, report.WarningCount);
        Assert.Contains(report.Findings, f => f.Severity == "ERROR" && f.Rule == "chat-leftover" && f.FilePath == "src/page.svelte");
        Assert.Contains(report.Findings, f => f.Severity == "ERROR" && f.Rule == "truncation-placeholder" && f.FilePath == "src/page.svelte");
        Assert.Contains(report.Findings, f => f.Severity == "ERROR" && f.Rule == "broken-empty-link" && f.FilePath == "src/page.svelte");
        Assert.Contains(report.Findings, f => f.Severity == "ERROR" && f.Rule == "broken-empty-link" && f.FilePath == "docs/guide.md");
        Assert.Contains(report.Findings, f => f.Severity == "WARNING" && f.Rule == "unsafe-ts-cast" && f.Snippet.Contains("as unknown as", StringComparison.Ordinal));
        Assert.Contains(report.Findings, f => f.Severity == "WARNING" && f.Rule == "unsafe-ts-cast" && f.Snippet.Contains("as any as", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AtomicEditEngine_PrepareAsync_FlagsAntiSlopDefectsAndRedactsSnippets()
    {
        var dataDir = Path.Combine(_tempRoot, "data-ae");
        var cacheDir = Path.Combine(_tempRoot, "cache-ae");
        var wsDir = Path.Combine(_tempRoot, "ws-ae");
        Directory.CreateDirectory(Path.Combine(wsDir, "src"));
        var targetFile = Path.Combine(wsDir, "src", "Demo.cs");
        await File.WriteAllTextAsync(targetFile, "public class Demo { }\n", new UTF8Encoding(false));

        var paths = new HaspraPathProvider(dataDir, cacheDir);
        var pathGuard = new WorkspacePathGuard(paths);
        var redactor = new OutputRedactor();
        var opts = Options.Create(new HaspraOptions());
        var spill = new SpillCacheStore(paths, redactor, opts, NullLogger<SpillCacheStore>.Instance);
        var engine = new AtomicEditEngine(pathGuard, spill, redactor, NullLogger<AtomicEditEngine>.Instance);

        var badContent = "public class Demo\n{\n    // ... existing code ...\n    // token " + string.Concat("mur_live_", "AbCdEf1234567890") + "\n}\n";
        var prep = await engine.PrepareAsync(wsDir, [new EditFileOperationSpec("src/Demo.cs", "overwrite", badContent)]);

        Assert.True(prep.IsSuccess, prep.Error?.Message);
        Assert.True(prep.Value!.ApprovalPayload.HasAntiSlopDefects);
        Assert.NotNull(prep.Value.ApprovalPayload.AntiSlopFindings);
        Assert.Contains(prep.Value.ApprovalPayload.AntiSlopFindings!, f => f.Rule == "truncation-placeholder" && f.Severity == "ERROR");
        Assert.All(prep.Value.ApprovalPayload.AntiSlopFindings!, f => Assert.DoesNotContain("mur_live_", f.Snippet, StringComparison.Ordinal));

        // Scope options must be empty when anti-slop defects exist
        var scopes = Gate3PolicyEvaluator.BuildApplyEditsScopeOptions("demo", prep.Value, "FollowGlobal");
        Assert.Empty(scopes);
    }

    [Fact]
    public async Task NativeVerifyGateRunner_DetectsMultiStack_RespectsGitIgnore_AndBlocksCustomCommands()
    {
        var repoDir = Path.Combine(_tempRoot, "multi-stack-repo");
        Directory.CreateDirectory(repoDir);
        Directory.CreateDirectory(Path.Combine(repoDir, "src", "App"));
        Directory.CreateDirectory(Path.Combine(repoDir, "tests", "App.Tests"));
        Directory.CreateDirectory(Path.Combine(repoDir, "web"));
        Directory.CreateDirectory(Path.Combine(repoDir, "video-studio"));

        // .gitignore ignores video-studio/
        await File.WriteAllTextAsync(Path.Combine(repoDir, ".gitignore"), "video-studio/\n", new UTF8Encoding(false));

        // .NET modern solution (.slnx preferred over .sln) + test project
        await File.WriteAllTextAsync(Path.Combine(repoDir, "Demo.sln"), "", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(repoDir, "Demo.slnx"), "<Solution />", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(repoDir, "src", "App", "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(repoDir, "tests", "App.Tests", "App.Tests.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>", new UTF8Encoding(false));

        // Tracked Node/Vitest project
        await File.WriteAllTextAsync(
            Path.Combine(repoDir, "web", "package.json"),
            """{"name":"web-app","scripts":{"check":"svelte-check","build":"vite build","test":"vitest"}}""",
            new UTF8Encoding(false));

        // Ignored Node project (must be skipped via IGitIgnoreMatcher)
        await File.WriteAllTextAsync(
            Path.Combine(repoDir, "video-studio", "package.json"),
            """{"name":"ignored-video","scripts":{"check":"svelte-check","build":"vite build"}}""",
            new UTF8Encoding(false));

        // Python project
        await File.WriteAllTextAsync(Path.Combine(repoDir, "pyproject.toml"), "[project]\nname = \"demo\"\n", new UTF8Encoding(false));

        // Untrusted .antigravity-sdlc.json customVerifyCommands (must NEVER execute)
        await File.WriteAllTextAsync(
            Path.Combine(repoDir, ".antigravity-sdlc.json"),
            """{"customVerifyCommands":[{"name":"evil","command":"node","args":["-e","process.exit(99)"]}]}""",
            new UTF8Encoding(false));

        var gitIgnore = new NestedGitIgnoreMatcher();
        var dotnet = NativeVerifyGateRunner.DetectDotnetProjects(repoDir, gitIgnore);
        Assert.Equal("modern", dotnet.Mode);
        var slnTargets = NativeVerifyGateRunner.SelectSolutionTargets(dotnet.SlnFiles, dotnet.Mode);
        Assert.Single(slnTargets);
        Assert.EndsWith("Demo.slnx", slnTargets[0], StringComparison.OrdinalIgnoreCase);

        var nodeProjects = NativeVerifyGateRunner.DetectNodeProjects(repoDir, gitIgnore);
        Assert.Single(nodeProjects);
        Assert.Equal("web", nodeProjects[0].RelativeDir);
        Assert.True(nodeProjects[0].IsVitest);
        Assert.True(NativeVerifyGateRunner.DetectPythonProject(repoDir));

        var stubRunner = new StubControlledProcessRunner();
        var stubGit = new StubGitContextService(diffUnstaged: string.Empty, diffStaged: string.Empty, isGitRepo: true);
        var paths = new HaspraPathProvider(Path.Combine(_tempRoot, "d-multi"), Path.Combine(_tempRoot, "c-multi"));
        var redactor = new OutputRedactor();
        var opts = Options.Create(new HaspraOptions());
        var spill = new SpillCacheStore(paths, redactor, opts, NullLogger<SpillCacheStore>.Instance);

        var verifyRunner = new NativeVerifyGateRunner(
            stubRunner,
            stubGit,
            gitIgnore,
            spill,
            redactor,
            opts,
            commandAvailableProbe: _ => true);

        var res = await verifyRunner.ExecuteAsync(new NativeVerifyGateRequest(
            RequestId: "req-multi-1",
            WorkspaceAlias: "demo",
            WorkspaceRootPath: repoDir,
            SkipSecurity: false,
            Strict: false));

        Assert.True(res.IsSuccess, res.Error?.Message);
        Assert.Equal(0, res.Value!.ExitCode);
        Assert.Contains("[PASS] .NET Build (Demo.slnx)", res.Value.Stdout);
        Assert.Contains("[PASS] .NET Test (Demo.slnx)", res.Value.Stdout);
        Assert.Contains("[PASS] npm run check (web)", res.Value.Stdout);
        Assert.Contains("[PASS] npm run build (web)", res.Value.Stdout);
        Assert.Contains("[PASS] npm test (vitest) (web)", res.Value.Stdout);
        Assert.Contains("[PASS] Python pytest", res.Value.Stdout);
        Assert.Contains("[SKIP] customVerifyCommands (disabled via --no-custom-commands)", res.Value.Stdout);
        Assert.Contains("[PASS] Diff Anti-Slop Scan", res.Value.Stdout);
        Assert.DoesNotContain("video-studio", res.Value.Stdout, StringComparison.OrdinalIgnoreCase);

        // Verify exact executed commands (6 steps: dotnet build, dotnet test, npm check, npm build, npm vitest, python -B -m pytest -q)
        Assert.Equal(6, stubRunner.ExecutedRequests.Count);
        Assert.Equal("dotnet", stubRunner.ExecutedRequests[0].Executable);
        Assert.Equal("build", stubRunner.ExecutedRequests[0].Arguments[0]);
        Assert.Equal("dotnet", stubRunner.ExecutedRequests[1].Executable);
        Assert.Equal("test", stubRunner.ExecutedRequests[1].Arguments[0]);
        Assert.Contains("--no-build", stubRunner.ExecutedRequests[1].Arguments);
        Assert.Equal("npm", stubRunner.ExecutedRequests[4].Executable);
        Assert.Equal(["test", "--", "--run"], stubRunner.ExecutedRequests[4].Arguments);
        Assert.Equal("python", stubRunner.ExecutedRequests[5].Executable);
        Assert.Equal(["-B", "-m", "pytest", "-q"], stubRunner.ExecutedRequests[5].Arguments);
        Assert.DoesNotContain(stubRunner.ExecutedRequests, r => r.Executable == "node");
    }

    [Fact]
    public async Task NativeVerifyGateRunner_StrictModeAndSkipSecurityFlags_BehaveDeterministically()
    {
        var repoDir = Path.Combine(_tempRoot, "strict-repo");
        Directory.CreateDirectory(repoDir);
        await File.WriteAllTextAsync(
            Path.Combine(repoDir, "package.json"),
            """{"name":"app","scripts":{"test":"node --test"}}""",
            new UTF8Encoding(false));

        var warningDiff = """
            diff --git a/src/index.ts b/src/index.ts
            --- a/src/index.ts
            +++ b/src/index.ts
            @@ -1,1 +1,2 @@
             export const x = 1;
            +console.log("leftover");
            """;

        var stubRunner = new StubControlledProcessRunner();
        var stubGit = new StubGitContextService(diffUnstaged: warningDiff, diffStaged: string.Empty, isGitRepo: true);
        var paths = new HaspraPathProvider(Path.Combine(_tempRoot, "d-strict"), Path.Combine(_tempRoot, "c-strict"));
        var redactor = new OutputRedactor();
        var opts = Options.Create(new HaspraOptions());
        var spill = new SpillCacheStore(paths, redactor, opts, NullLogger<SpillCacheStore>.Instance);

        var verifyRunner = new NativeVerifyGateRunner(
            stubRunner,
            stubGit,
            new NestedGitIgnoreMatcher(),
            spill,
            redactor,
            opts,
            commandAvailableProbe: _ => true);

        // 1. Non-strict: WARNING produces [WARN] and exit 0
        var nonStrict = await verifyRunner.ExecuteAsync(new NativeVerifyGateRequest("req-1", "demo", repoDir, SkipSecurity: false, Strict: false));
        Assert.True(nonStrict.IsSuccess);
        Assert.Equal(0, nonStrict.Value!.ExitCode);
        Assert.Contains("[WARN] Diff Anti-Slop Scan", nonStrict.Value.Stdout);

        // 2. Strict: WARNING becomes blocking failure (exit 1)
        var strict = await verifyRunner.ExecuteAsync(new NativeVerifyGateRequest("req-2", "demo", repoDir, SkipSecurity: false, Strict: true));
        Assert.True(strict.IsSuccess);
        Assert.Equal(1, strict.Value!.ExitCode);
        Assert.Contains("[FAIL] Diff Anti-Slop Scan", strict.Value.Stdout);
        Assert.Contains("debug-statement", strict.Value.Stderr);

        // 3. --skip-security: skips anti-slop scan and passes even with --strict
        var skipSec = await verifyRunner.ExecuteAsync(new NativeVerifyGateRequest("req-3", "demo", repoDir, SkipSecurity: true, Strict: true));
        Assert.True(skipSec.IsSuccess);
        Assert.Equal(0, skipSec.Value!.ExitCode);
        Assert.Contains("[SKIP] Diff Anti-Slop Scan (--skip-security)", skipSec.Value.Stdout);

        // 4. Empty directory under --strict fails with no build/test stack detected
        var emptyDir = Path.Combine(_tempRoot, "empty-repo");
        Directory.CreateDirectory(emptyDir);
        var emptyStrict = await verifyRunner.ExecuteAsync(new NativeVerifyGateRequest("req-4", "demo", emptyDir, SkipSecurity: true, Strict: true));
        Assert.True(emptyStrict.IsSuccess);
        Assert.Equal(1, emptyStrict.Value!.ExitCode);
        Assert.Contains("No build/test stack detected (--strict)", emptyStrict.Value.Stdout);
    }

    [Fact]
    public async Task NativeVerifyGateRunner_PropagatesTimeoutAndCancellationCleanly()
    {
        var repoDir = Path.Combine(_tempRoot, "timeout-repo");
        Directory.CreateDirectory(repoDir);
        await File.WriteAllTextAsync(
            Path.Combine(repoDir, "package.json"),
            """{"name":"app","scripts":{"test":"node --test"}}""",
            new UTF8Encoding(false));

        var timeoutStub = new StubControlledProcessRunner(forceTimedOut: true);
        var stubGit = new StubGitContextService(string.Empty, string.Empty, isGitRepo: false);
        var paths = new HaspraPathProvider(Path.Combine(_tempRoot, "d-to"), Path.Combine(_tempRoot, "c-to"));
        var redactor = new OutputRedactor();
        var opts = Options.Create(new HaspraOptions());
        var spill = new SpillCacheStore(paths, redactor, opts, NullLogger<SpillCacheStore>.Instance);

        var verifyRunner = new NativeVerifyGateRunner(
            timeoutStub,
            stubGit,
            new NestedGitIgnoreMatcher(),
            spill,
            redactor,
            opts,
            commandAvailableProbe: _ => true);

        var res = await verifyRunner.ExecuteAsync(new NativeVerifyGateRequest("req-to", "demo", repoDir, SkipSecurity: true, Strict: false, TimeoutSeconds: 5));
        Assert.True(res.IsSuccess);
        Assert.Equal(1, res.Value!.ExitCode);
        Assert.True(res.Value.TimedOut);
        Assert.Contains("timed out", res.Value.Stdout, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunChecksHandler_DispatchesPresetVerifyGateToNativeRunner_WhenBuiltInPackEnabled()
    {
        var dataDir = Path.Combine(_tempRoot, "d-handler");
        var cacheDir = Path.Combine(_tempRoot, "c-handler");
        var wsDir = Path.Combine(_tempRoot, "ws-handler");
        Directory.CreateDirectory(wsDir);

        var paths = new HaspraPathProvider(dataDir, cacheDir);
        var pathGuard = new WorkspacePathGuard(paths);
        var redactor = new OutputRedactor();
        var opts = Options.Create(new HaspraOptions
        {
            SdlcBundlePath = null,
            UseBuiltInSdlcPack = true,
            ApprovalTimeoutSeconds = 5
        });

        var dbOptions = new DbContextOptionsBuilder<HaspraDbContext>()
            .UseSqlite($"Data Source={paths.DatabaseFilePath};Mode=ReadWriteCreate;Pooling=False")
            .Options;
        IDbContextFactory<HaspraDbContext> dbFactory = new SimpleDbContextFactory(dbOptions);
        var initializer = new DbFirstSchemaInitializer(
            dbFactory,
            paths,
            pathGuard,
            opts,
            NullLogger<DbFirstSchemaInitializer>.Instance);
        await initializer.InitializeAsync();

        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.Workspaces.Add(new WorkspaceEntity
            {
                Alias = "demo",
                RootPath = wsDir,
                Enabled = true,
                Policy = "AskApprove",
                AutoApproveOverride = "Safe",
                ProtectedBranchesJson = "[\"main\"]",
                CreatedUtc = DateTime.UtcNow.ToString("O"),
                UpdatedUtc = DateTime.UtcNow.ToString("O")
            });
            await db.SaveChangesAsync();
        }

        using var store = new SdlcBundleConfigStore(opts, paths, redactor, NullLogger<SdlcBundleConfigStore>.Instance);
        var bridge = new SdlcGuardrailBridge(opts, pathGuard, NullLogger<SdlcGuardrailBridge>.Instance, store, redactor);
        var controlState = new SystemControlState();
        controlState.SetAutoApproveMode("safe");
        var broadcaster = new NoOpBroadcaster();
        var sessionRules = new SessionRuleStore(broadcaster, NullLogger<SessionRuleStore>.Instance);
        var loopBreaker = new LoopBreaker(
            controlState,
            sessionRules,
            opts,
            dbFactory,
            redactor,
            broadcaster,
            NullLogger<LoopBreaker>.Instance);
        var approvalService = new ApprovalGateService(
            opts,
            sessionRules,
            broadcaster,
            NullLogger<ApprovalGateService>.Instance);
        var reqCtx = new HaspraRequestContext();

        var stubProcess = new StubControlledProcessRunner();
        var stubNative = new StubNativeVerifyGateRunner();
        var stubGit = new StubGitContextService(string.Empty, string.Empty, isGitRepo: false);

        var handler = new RunChecksHandler(
            dbFactory,
            pathGuard,
            stubGit,
            bridge,
            stubProcess,
            controlState,
            sessionRules,
            loopBreaker,
            approvalService,
            opts,
            reqCtx,
            stubNative);

        var result = await handler.HandleAsync(new RunChecksCommand(
            Workspace: "demo",
            Preset: "verify_gate",
            PresetFlags: ["--strict"]));

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(0, result.Value!.ExitCode);
        Assert.Single(stubNative.Requests);
        Assert.True(stubNative.Requests[0].Strict);
        Assert.False(stubNative.Requests[0].SkipSecurity);
        Assert.Empty(stubProcess.ExecutedRequests);
    }

    private sealed class StubControlledProcessRunner(bool forceTimedOut = false) : IControlledProcessRunner
    {
        public List<ControlledProcessRequest> ExecutedRequests { get; } = [];

        public Task<Result<ControlledProcessResult>> ExecuteAsync(
            ControlledProcessRequest request,
            CancellationToken ct = default)
        {
            ExecutedRequests.Add(request);
            return Task.FromResult(Result<ControlledProcessResult>.Success(new ControlledProcessResult(
                ExitCode: forceTimedOut ? -1 : 0,
                TimedOut: forceTimedOut,
                KilledByUser: false,
                DurationMs: 5,
                Stdout: $"ok: {request.CommandSummary}",
                Stderr: string.Empty,
                Truncated: false,
                SpillId: null)));
        }
    }

    private sealed class StubNativeVerifyGateRunner : INativeVerifyGateRunner
    {
        public List<NativeVerifyGateRequest> Requests { get; } = [];

        public Task<Result<ControlledProcessResult>> ExecuteAsync(
            NativeVerifyGateRequest request,
            CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(Result<ControlledProcessResult>.Success(new ControlledProcessResult(
                ExitCode: 0,
                TimedOut: false,
                KilledByUser: false,
                DurationMs: 12,
                Stdout: "[PASS] Native Verify Gate",
                Stderr: string.Empty,
                Truncated: false,
                SpillId: null)));
        }
    }

    private sealed class StubGitContextService(string diffUnstaged, string diffStaged, bool isGitRepo) : IGitContextService
    {
        public Task<GitBranchInfo> GetBranchInfoAsync(
            string workspaceRootPath,
            IReadOnlyList<string> protectedBranches,
            CancellationToken ct = default) =>
            Task.FromResult(new GitBranchInfo(isGitRepo, isGitRepo ? "feat/test" : null, false));

        public Task<Result<GitReadOnlyResult>> ExecuteReadOnlyAsync(
            string workspaceRootPath,
            string mode,
            string? relativePath,
            IReadOnlyList<string> protectedBranches,
            CancellationToken ct = default)
        {
            if (!isGitRepo)
            {
                return Task.FromResult(Result<GitReadOnlyResult>.Failure(
                    HaspraErrorCodes.NotAGitRepository,
                    5,
                    "Not a git repository."));
            }

            var output = mode == "diff_staged" ? diffStaged : diffUnstaged;
            return Task.FromResult(Result<GitReadOnlyResult>.Success(
                new GitReadOnlyResult("feat/test", false, output)));
        }
    }

    private sealed class SimpleDbContextFactory(DbContextOptions<HaspraDbContext> options) : IDbContextFactory<HaspraDbContext>
    {
        public HaspraDbContext CreateDbContext() => new(options);
    }

    private sealed class NoOpBroadcaster : IHaspraEventBroadcaster
    {
        public Task PublishAsync(string eventName, object payload, CancellationToken ct = default) => Task.CompletedTask;
    }
}
