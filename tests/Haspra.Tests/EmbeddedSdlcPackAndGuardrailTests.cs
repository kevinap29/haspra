using System.ComponentModel;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Features.McpTools;
using Haspra.Execution;
using Haspra.Host.Cli;
using Haspra.Host.Mcp;
using Haspra.Host.Services;
using Haspra.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using Xunit;

namespace Haspra.Tests;

public sealed class EmbeddedSdlcPackAndGuardrailTests : IDisposable
{
    private readonly string _tempRoot;

    public EmbeddedSdlcPackAndGuardrailTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"haspra-pr1-tests-{Guid.NewGuid():N}");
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
            // Ignore temp cleanup errors on Windows file handles
        }
    }

    [Fact]
    public void EmbeddedSdlcPackProvider_LoadsAllManifestArtifactsAndSkillTriggers()
    {
        var provider = new EmbeddedSdlcPackProvider();

        Assert.False(string.IsNullOrWhiteSpace(provider.PackVersion));
        Assert.Equal(11, provider.GetAgents().Count);
        Assert.Equal(4, provider.GetRules().Count);
        Assert.Equal(5, provider.GetSkills().Count);

        var triggers = provider.GetSkillTriggers();
        Assert.Equal(5, triggers.Count);
        Assert.Contains("dotnet", triggers["dotnet-cqrs-patterns"].Keywords);
        Assert.Contains("**/*.sql", triggers["db-sql-patterns"].Globs);

        foreach (var agent in provider.GetAgents())
        {
            Assert.True(
                provider.TryGetArtifact("agent", agent, out var relPath, out var content),
                $"Missing embedded agent '{agent}'.");
            Assert.StartsWith("builtin://sdlc-pack/agents/", relPath, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(content));
        }

        foreach (var rule in provider.GetRules())
        {
            Assert.True(
                provider.TryGetArtifact("rule", rule, out var relPath, out var content),
                $"Missing embedded rule '{rule}'.");
            Assert.StartsWith("builtin://sdlc-pack/rules/", relPath, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(content));
        }

        foreach (var skill in provider.GetSkills())
        {
            Assert.True(
                provider.TryGetArtifact("skill", skill, out var relPath, out var content),
                $"Missing embedded skill '{skill}'.");
            Assert.StartsWith("builtin://sdlc-pack/skills/", relPath, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(content));
        }

        Assert.False(provider.TryGetArtifact("agent", "nonexistent-agent", out _, out _));
        Assert.False(provider.TryGetArtifact("unknown", "team-lead", out _, out _));
    }

    [Fact]
    public async Task LoadSdlcContext_Option1A_PriorityCustomOverBuiltInOverSilentSkip()
    {
        var dataDir = Path.Combine(_tempRoot, "data-priority");
        var cacheDir = Path.Combine(_tempRoot, "cache-priority");
        var paths = new HaspraPathProvider(dataDir, cacheDir);
        var pathGuard = new WorkspacePathGuard(paths);
        var redactor = new OutputRedactor();
        var embeddedPack = new EmbeddedSdlcPackProvider();

        // 1. Legacy config (SdlcBundlePath == null, UseBuiltInSdlcPack == null) -> SilentSkip (Option 1A)
        var legacyOptions = Options.Create(new HaspraOptions
        {
            SdlcBundlePath = null,
            UseBuiltInSdlcPack = null
        });
        var spillLegacy = new SpillCacheStore(paths, redactor, legacyOptions, NullLogger<SpillCacheStore>.Instance);
        using var legacyStore = new SdlcBundleConfigStore(legacyOptions, paths, redactor, NullLogger<SdlcBundleConfigStore>.Instance);
        var legacyHandler = new LoadSdlcContextHandler(legacyOptions, pathGuard, spillLegacy, redactor, legacyStore, embeddedPack);

        var legacyCatalog = await legacyHandler.HandleAsync(new LoadSdlcContextQuery("catalog"));
        Assert.True(legacyCatalog.IsSuccess);
        Assert.Equal("silent_skip", legacyCatalog.Value!.Status);

        // 2. Built-in enabled (SdlcBundlePath == null, UseBuiltInSdlcPack == true) -> serves embedded pack + skillTriggers
        var enableRes = await legacyStore.SetPreferenceAsync(null, useBuiltInSdlcPack: true);
        Assert.True(enableRes.IsSuccess);

        var builtInCatalog = await legacyHandler.HandleAsync(new LoadSdlcContextQuery("catalog"));
        Assert.True(builtInCatalog.IsSuccess);
        Assert.Equal("catalog", builtInCatalog.Value!.Status);
        Assert.Equal("builtin", builtInCatalog.Value.Source);
        Assert.Equal(11, builtInCatalog.Value.Agents!.Count);
        Assert.Equal(4, builtInCatalog.Value.Rules!.Count);
        Assert.Equal(5, builtInCatalog.Value.Skills!.Count);
        Assert.NotNull(builtInCatalog.Value.SkillTriggers);
        Assert.Contains("dotnet-cqrs-patterns", builtInCatalog.Value.SkillTriggers!.Keys);

        var builtInAgent = await legacyHandler.HandleAsync(new LoadSdlcContextQuery("agent", "team-lead"));
        Assert.True(builtInAgent.IsSuccess);
        Assert.Equal("loaded", builtInAgent.Value!.Status);
        Assert.Equal("builtin", builtInAgent.Value.Source);
        Assert.Contains("SDLC Team Lead", builtInAgent.Value.Content, StringComparison.Ordinal);

        // 3. Custom SdlcBundlePath takes precedence over BuiltIn even while UseBuiltInSdlcPack == true
        var customBundleDir = Path.Combine(_tempRoot, "custom-bundle");
        Directory.CreateDirectory(Path.Combine(customBundleDir, "agents"));
        await File.WriteAllTextAsync(
            Path.Combine(customBundleDir, "agents", "team-lead.md"),
            "# Custom Override Team Lead\n",
            new UTF8Encoding(false));

        var customRes = await legacyStore.SetPreferenceAsync(customBundleDir, useBuiltInSdlcPack: true);
        Assert.True(customRes.IsSuccess);

        var customAgent = await legacyHandler.HandleAsync(new LoadSdlcContextQuery("agent", "team-lead"));
        Assert.True(customAgent.IsSuccess);
        Assert.Equal("loaded", customAgent.Value!.Status);
        Assert.Equal("custom", customAgent.Value.Source);
        Assert.Contains("Custom Override Team Lead", customAgent.Value.Content, StringComparison.Ordinal);

        // 4. Explicit opt-out (SdlcBundlePath == null, UseBuiltInSdlcPack == false) -> SilentSkip
        var disableRes = await legacyStore.SetPreferenceAsync(null, useBuiltInSdlcPack: false);
        Assert.True(disableRes.IsSuccess);

        var disabledCatalog = await legacyHandler.HandleAsync(new LoadSdlcContextQuery("catalog"));
        Assert.True(disabledCatalog.IsSuccess);
        Assert.Equal("silent_skip", disabledCatalog.Value!.Status);
    }

    [Fact]
    public async Task SdlcGuardrailBridge_BuiltInMode_EnforcesNativeGuardrailsWithoutNode()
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
        bridge.NodeExecutable = "nonexistent-node-binary-for-native-test";

        Assert.Equal("BuiltIn", bridge.GuardrailStatus);

        // Allowed dotnet build runs without Node.js and records builtin-sdlc-guardrails
        var okRes = await bridge.EvaluateAndResolveAsync(new GuardrailCommandSpec(
            WorkspaceRootPath: wsDir,
            WorkingDirectory: wsDir,
            Executable: "dotnet",
            Arguments: ["build"]));
        Assert.True(okRes.IsSuccess, okRes.Error?.Message);
        Assert.False(okRes.Value!.UsedSdlcScript);
        Assert.Contains("builtin-sdlc-guardrails", okRes.Value.RulesChecked);

        // Option 1A legacy config (null) reports SilentSkip
        await store.SetPreferenceAsync(null, useBuiltInSdlcPack: null);
        Assert.Equal("SilentSkip", bridge.GuardrailStatus);
    }

    [Theory]
    [InlineData("sqlite3 app.db \"SELECT 1\"", "DB-first")]
    [InlineData("psql -U postgres", "DB-first")]
    [InlineData("sqlcmd -S localhost", "DB-first")]
    [InlineData("dotnet ef migrations add Init", "dotnet ef migrations")]
    [InlineData("dotnet ef -p src/App database update", "dotnet ef database update")]
    [InlineData("git commit -m \"auto\"", "git commit")]
    [InlineData("git push --force origin feat/x", "Force push")]
    [InlineData("git push -f origin feat/x", "Force push")]
    [InlineData("git push --force-with-lease origin feat/x", "Force push")]
    [InlineData("git push origin +HEAD:feat/x", "Force push")]
    [InlineData("git push origin main", "protected branch")]
    [InlineData("git push origin HEAD:refs/heads/master", "protected branch")]
    [InlineData("git reset --hard HEAD~1", "git reset --hard")]
    [InlineData("git clean -fd", "git clean")]
    [InlineData("git checkout -- .", "git checkout")]
    [InlineData("git restore .", "git restore")]
    [InlineData("git branch -D main", "Force-deleting protected branch")]
    [InlineData("git stash clear", "git stash clear")]
    [InlineData("rm -rf /", "rm -rf")]
    [InlineData("rm -rf .", "rm -rf")]
    [InlineData("rm -rf C:\\", "rm -rf")]
    [InlineData("Remove-Item -Recurse -Force .", "Remove-Item")]
    [InlineData("sudo env GIT_DIR=.git rtk git push origin main", "protected branch")]
    [InlineData("bash -c \"git reset --hard\"", "git reset --hard")]
    [InlineData("echo $(sqlite3 test.db)", "DB-first")]
    public void BuiltInGuardrailEvaluator_BlocksDangerousCommands(string command, string expectedFragment)
    {
        var reason = BuiltInSdlcGuardrailEvaluator.EvaluateCommandLine(
            command,
            new BuiltInGuardrailOptions
            {
                Cwd = _tempRoot,
                BranchResolver = (_, _, _) => "feat/safe-branch",
                RepoConfig = new RepoSdlcConfig()
            });

        Assert.NotNull(reason);
        Assert.Contains(expectedFragment, reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("dotnet build Haspra.slnx")]
    [InlineData("dotnet test Haspra.slnx")]
    [InlineData("git status --short")]
    [InlineData("git push origin feat/my-branch")]
    [InlineData("git clean -fdn")]
    [InlineData("git restore --staged .")]
    [InlineData("git branch -D feat/old-branch")]
    [InlineData("rm -rf ./dist/tmp-build")]
    [InlineData("Remove-Item -Recurse -Force ./obj")]
    public void BuiltInGuardrailEvaluator_AllowsSafeCommands(string command)
    {
        var reason = BuiltInSdlcGuardrailEvaluator.EvaluateCommandLine(
            command,
            new BuiltInGuardrailOptions
            {
                Cwd = _tempRoot,
                BranchResolver = (_, _, _) => "feat/safe-branch",
                RepoConfig = new RepoSdlcConfig()
            });

        Assert.Null(reason);
    }

    [Fact]
    public void BuiltInGuardrailEvaluator_BlocksImplicitPushOnProtectedBranch_AndRespectsRepoOptOutAndDepth()
    {
        // Implicit push on protected branch
        var implicitPush = BuiltInSdlcGuardrailEvaluator.EvaluateCommandLine(
            "git push",
            new BuiltInGuardrailOptions
            {
                Cwd = _tempRoot,
                BranchResolver = (_, _, _) => "main",
                RepoConfig = new RepoSdlcConfig()
            });
        Assert.NotNull(implicitPush);
        Assert.Contains("Implicit git push", implicitPush, StringComparison.Ordinal);

        // PowerShell -EncodedCommand decoding
        var encodedCmd = Convert.ToBase64String(Encoding.Unicode.GetBytes("git reset --hard"));
        var encodedDeny = BuiltInSdlcGuardrailEvaluator.EvaluateCommandLine(
            $"pwsh -EncodedCommand {encodedCmd}",
            new BuiltInGuardrailOptions { Cwd = _tempRoot, RepoConfig = new RepoSdlcConfig() });
        Assert.NotNull(encodedDeny);
        Assert.Contains("git reset --hard", encodedDeny, StringComparison.Ordinal);

        // Unreadable -EncodedCommand is blocked fail-closed
        var badEncoded = BuiltInSdlcGuardrailEvaluator.EvaluateCommandLine(
            "pwsh -ec !!!not-base64!!!",
            new BuiltInGuardrailOptions { Cwd = _tempRoot, RepoConfig = new RepoSdlcConfig() });
        Assert.NotNull(badEncoded);
        Assert.Contains("EncodedCommand", badEncoded, StringComparison.Ordinal);

        // Nesting depth > 3 is blocked
        var deepNested = BuiltInSdlcGuardrailEvaluator.EvaluateCommandLine(
            "bash -c \"bash -c 'bash -c \\\"bash -c echo\\\"'\"",
            new BuiltInGuardrailOptions { Cwd = _tempRoot, Depth = 4, RepoConfig = new RepoSdlcConfig() });
        Assert.NotNull(deepNested);
        Assert.Contains("nesting depth", deepNested, StringComparison.OrdinalIgnoreCase);

        // Per-repo .antigravity-sdlc.json opt-out (code-first allows dotnet ef migrations, still blocks git push main)
        var repoDir = Path.Combine(_tempRoot, "code-first-repo");
        Directory.CreateDirectory(Path.Combine(repoDir, ".git"));
        File.WriteAllText(
            Path.Combine(repoDir, ".antigravity-sdlc.json"),
            """{"preset": "code-first"}""",
            new UTF8Encoding(false));

        Assert.Null(BuiltInSdlcGuardrailEvaluator.EvaluateCommandLine(
            "dotnet ef migrations add Initial",
            new BuiltInGuardrailOptions { Cwd = repoDir }));
        Assert.NotNull(BuiltInSdlcGuardrailEvaluator.EvaluateCommandLine(
            "git push origin main",
            new BuiltInGuardrailOptions { Cwd = repoDir }));

        // AGENTS.md fenced code block example must NOT activate opt-out
        var fencedMd = """
            # Example
            ```markdown
            <!-- antigravity-sdlc: allowEfMigrations=true -->
            ```
            """;
        Assert.Null(BuiltInSdlcGuardrailEvaluator.ParseAgentsMdOptOut(fencedMd));

        var liveMd = "# Repo\n<!-- antigravity-sdlc: allowEfMigrations=true; allowDirectDbCli=sqlite3 -->\n";
        var parsedMd = BuiltInSdlcGuardrailEvaluator.ParseAgentsMdOptOut(liveMd);
        Assert.NotNull(parsedMd);
        Assert.True(parsedMd!.AllowEfMigrations);
        Assert.Contains("sqlite3", parsedMd.AllowedDirectDbClis!);
    }

    [Fact]
    public async Task CliGuardrailCheck_StandaloneSubcommand_EvaluatesStdinFailClosedAndAllowDeny()
    {
        Assert.True(CliCommandHandler.IsCliInvocation(["guardrail-check"]));

        // 1. Safe command -> allow
        using (var stdin = new StringReader("""{"tool_input":{"CommandLine":"dotnet test Haspra.slnx"}}"""))
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await CliCommandHandler.TryHandleStandaloneAsync(
                ["guardrail-check"],
                CancellationToken.None,
                stdout,
                stderr,
                stdin);
            Assert.Equal(0, exit);
            using var doc = JsonDocument.Parse(stdout.ToString());
            Assert.Equal("allow", doc.RootElement.GetProperty("decision").GetString());
        }

        // 2. Destructive command -> deny with reason
        using (var stdin = new StringReader("""{"tool_input":{"CommandLine":"git push --force origin main"}}"""))
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await CliCommandHandler.TryHandleStandaloneAsync(
                ["guardrail-check"],
                CancellationToken.None,
                stdout,
                stderr,
                stdin);
            Assert.Equal(0, exit);
            using var doc = JsonDocument.Parse(stdout.ToString());
            Assert.Equal("deny", doc.RootElement.GetProperty("decision").GetString());
            Assert.Contains("Force push", doc.RootElement.GetProperty("reason").GetString(), StringComparison.Ordinal);
        }

        // 3. Empty/malformed stdin -> fail-closed deny
        using (var stdin = new StringReader("{not-valid-json"))
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await CliCommandHandler.TryHandleStandaloneAsync(
                ["guardrail-check"],
                CancellationToken.None,
                stdout,
                stderr,
                stdin);
            Assert.Equal(0, exit);
            using var doc = JsonDocument.Parse(stdout.ToString());
            Assert.Equal("deny", doc.RootElement.GetProperty("decision").GetString());
        }
    }

    [Fact]
    public async Task CliInit_AndSetupBuiltInFlag_WriteUseBuiltInSdlcPackOption1A()
    {
        var dataDir = Path.Combine(_tempRoot, "data-init");
        var cacheDir = Path.Combine(_tempRoot, "cache-init");
        var paths = new HaspraPathProvider(dataDir, cacheDir);

        // haspra init writes useBuiltInSdlcPack: true for brand-new installs
        var created = await CliCommandHandler.EnsureDefaultConfigFileAsync(paths);
        Assert.True(created);

        var initConfig = JsonSerializer.Deserialize<HaspraOptions>(
            await File.ReadAllTextAsync(paths.ConfigFilePath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(initConfig);
        Assert.True(initConfig!.UseBuiltInSdlcPack);
        Assert.True(initConfig.IsBuiltInSdlcPackEffective);

        // haspra setup --non-interactive --sdlc-bundle builtin sets built-in mode cleanly
        var setupDataDir = Path.Combine(_tempRoot, "data-setup-builtin");
        var setupPaths = new HaspraPathProvider(setupDataDir, Path.Combine(_tempRoot, "cache-setup-builtin"));
        var protector = OperatingSystem.IsWindows()
            ? (ISecretProtector)new WindowsDpapiSecretProtector()
            : new UnixFileModeSecretProtector();
        var authSvc = new BearerTokenAuthService(
            setupPaths,
            protector,
            Options.Create(new HaspraOptions()),
            NullLogger<BearerTokenAuthService>.Instance);
        var pathGuard = new WorkspacePathGuard(setupPaths);

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await SetupWizardCommand.ExecuteAsync(
                ["setup", "--non-interactive", "--proxy", "caddy", "--sdlc-bundle", "builtin"],
                setupPaths,
                authSvc,
                pathGuard,
                stdin: TextReader.Null,
                stdout: stdout,
                stderr: stderr,
                cloudflaredDirOverride: Path.Combine(_tempRoot, "cf-builtin"),
                ct: CancellationToken.None);

            Assert.Equal(0, exit);
            Assert.Equal(string.Empty, stderr.ToString());
            Assert.Contains("built-in embedded pack", stdout.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        var setupConfig = JsonSerializer.Deserialize<HaspraOptions>(
            await File.ReadAllTextAsync(setupPaths.ConfigFilePath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(setupConfig);
        Assert.Null(setupConfig!.SdlcBundlePath);
        Assert.True(setupConfig.UseBuiltInSdlcPack);
    }

    [Fact]
    public void HaspraMcpTools_AllEightToolsHaveGlamaReadyAnnotationsAndDescriptions()
    {
        var toolMethods = typeof(HaspraMcpTools)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(m => (Method: m, Attr: m.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(x => x.Attr is not null)
            .ToDictionary(x => x.Attr!.Name!, x => x, StringComparer.Ordinal);

        Assert.Equal(8, toolMethods.Count);

        string[] readOnlyTools =
        [
            "list_workspaces",
            "batch_search",
            "quick_outline",
            "read_slices",
            "git_status_diff",
            "load_sdlc_context"
        ];

        foreach (var toolName in readOnlyTools)
        {
            Assert.True(toolMethods.TryGetValue(toolName, out var entry), $"Missing MCP tool '{toolName}'.");
            Assert.False(string.IsNullOrWhiteSpace(entry.Attr!.Title));
            Assert.True(entry.Attr.ReadOnly, $"Tool '{toolName}' should be ReadOnly=true.");
            Assert.False(entry.Attr.Destructive, $"Tool '{toolName}' should be Destructive=false.");
            Assert.True(entry.Attr.Idempotent, $"Tool '{toolName}' should be Idempotent=true.");
            Assert.False(entry.Attr.OpenWorld, $"Tool '{toolName}' should be OpenWorld=false.");

            Assert.True(entry.Attr.UseStructuredContent, $"Tool '{toolName}' should enable UseStructuredContent=true.");
            Assert.NotNull(entry.Attr.OutputSchemaType);

            var desc = entry.Method.GetCustomAttribute<DescriptionAttribute>()?.Description;
            Assert.False(string.IsNullOrWhiteSpace(desc));
            Assert.True(desc!.Length >= 80, $"Tool '{toolName}' description is too short for Glama TDQS ({desc.Length} chars).");
        }

        string[] mutatingTools = ["apply_edits", "run_checks"];
        foreach (var toolName in mutatingTools)
        {
            Assert.True(toolMethods.TryGetValue(toolName, out var entry), $"Missing MCP tool '{toolName}'.");
            Assert.False(string.IsNullOrWhiteSpace(entry.Attr!.Title));
            Assert.False(entry.Attr.ReadOnly, $"Tool '{toolName}' should be ReadOnly=false.");
            Assert.True(entry.Attr.Destructive, $"Tool '{toolName}' should be Destructive=true.");
            Assert.False(entry.Attr.Idempotent, $"Tool '{toolName}' should be Idempotent=false.");
            Assert.False(entry.Attr.OpenWorld, $"Tool '{toolName}' should be OpenWorld=false.");
            Assert.True(entry.Attr.UseStructuredContent, $"Tool '{toolName}' should enable UseStructuredContent=true.");
            Assert.NotNull(entry.Attr.OutputSchemaType);

            var desc = entry.Method.GetCustomAttribute<DescriptionAttribute>()?.Description;
            Assert.False(string.IsNullOrWhiteSpace(desc));
            Assert.True(desc!.Length >= 80, $"Tool '{toolName}' description is too short for Glama TDQS ({desc.Length} chars).");
        }
    }

    [Fact]
    public void EmbeddedSdlcPack_V116_AlignsDualModeMemorySyncProtectedBranchesAndReleaseParity()
    {
        var pack = new EmbeddedSdlcPackProvider();
        Assert.Equal("1.1.6", pack.PackVersion);

        Assert.True(pack.TryGetArtifact("agent", "qa-auditor", out _, out var qaAuditor));
        Assert.True(pack.TryGetArtifact("agent", "ui-prototyper", out _, out var uiPrototyper));
        Assert.True(pack.TryGetArtifact("agent", "team-lead", out _, out var teamLead));
        Assert.True(pack.TryGetArtifact("agent", "frontend-mobile", out _, out var frontendMobile));
        Assert.True(pack.TryGetArtifact("agent", "devops-release", out _, out var devopsRelease));
        Assert.True(pack.TryGetArtifact("agent", "webforms-legacy", out _, out var webformsLegacy));
        Assert.True(pack.TryGetArtifact("agent", "fullstack-engineer", out _, out var fullstackEngineer));
        Assert.True(pack.TryGetArtifact("rule", "TEAM_LEAD_OPTIONAL_GATES", out _, out var optionalGates));
        Assert.True(pack.TryGetArtifact("rule", "ENGINEERING_RULES", out _, out var engineeringRules));
        Assert.True(pack.TryGetArtifact("skill", "frontend-mobile-patterns", out _, out var frontendSkill));

        // P1: qa-auditor forbids agy-fast apply_edits/run_checks while permitting Haspra MCP run_checks(preset: "verify_gate")
        Assert.Contains("Calling `agy-fast` `apply_edits` or `agy-fast` `run_checks`", qaAuditor, StringComparison.Ordinal);
        Assert.Contains("run_checks(preset: \"verify_gate\")` IS permitted", qaAuditor, StringComparison.Ordinal);

        // P2: ui-prototyper removes remote npx download and uses dual-mode UI_STANDARDS
        Assert.DoesNotContain("npx -y modern-web-guidance@latest", uiPrototyper, StringComparison.Ordinal);
        Assert.Contains("haspra-sdlc", uiPrototyper, StringComparison.Ordinal);
        Assert.Contains("load_sdlc_context", uiPrototyper, StringComparison.Ordinal);

        // P3: team-lead renames Central Memory Sync heading to Memory MCP Sync
        Assert.Contains("### Memory MCP Sync", teamLead, StringComparison.Ordinal);
        Assert.DoesNotContain("### Central Memory Sync", teamLead, StringComparison.Ordinal);

        // P4: TEAM_LEAD_OPTIONAL_GATES no longer prescribes legacy add-on updater script
        Assert.DoesNotContain(@".\update.ps1 -AddStacks", optionalGates, StringComparison.Ordinal);
        Assert.DoesNotContain("bash update.sh --add-stacks", optionalGates, StringComparison.Ordinal);
        Assert.Contains("haspra clients sync", optionalGates, StringComparison.Ordinal);

        // P5: ENGINEERING_RULES protects production; MAUI/Blazor Docs section includes Microsoft Learn Docs MCP parity
        Assert.Contains("`production`", engineeringRules, StringComparison.Ordinal);
        var mauiSectionIdx = frontendSkill.IndexOf("## 2. .NET MAUI Hybrid Blazor", StringComparison.Ordinal);
        var uiSectionIdx = frontendSkill.IndexOf("## 3. UI Standards", StringComparison.Ordinal);
        Assert.True(mauiSectionIdx >= 0 && uiSectionIdx > mauiSectionIdx);
        var mauiSection = frontendSkill[mauiSectionIdx..uiSectionIdx];
        Assert.Contains("microsoft_docs_search", mauiSection, StringComparison.Ordinal);
        Assert.Contains("microsoft_docs_fetch", mauiSection, StringComparison.Ordinal);
        Assert.Contains("microsoft_code_sample_search", mauiSection, StringComparison.Ordinal);

        // P6: Canonical repo_name precedence and semantic anti-miss rule in team-lead and TEAM_LEAD_OPTIONAL_GATES
        foreach (var doc in new[] { teamLead, optionalGates })
        {
            Assert.Contains("min_score: 0.60", doc, StringComparison.Ordinal);
            Assert.Contains("memory_list", doc, StringComparison.Ordinal);
            Assert.Contains("Vaultra Memory", doc, StringComparison.Ordinal);
            Assert.Contains("repo_name", doc, StringComparison.Ordinal);
        }

        // P7: Release version & changelog parity checks in team-lead and qa-auditor
        foreach (var doc in new[] { teamLead, qaAuditor })
        {
            Assert.Contains("CHANGELOG.md", doc, StringComparison.Ordinal);
            Assert.Contains("packVersion", doc, StringComparison.Ordinal);
        }

        // Dual-mode: all 9 pack docs referencing haspra-sdlc also document load_sdlc_context
        foreach (var (name, content) in new[]
        {
            ("team-lead", teamLead),
            ("qa-auditor", qaAuditor),
            ("frontend-mobile", frontendMobile),
            ("devops-release", devopsRelease),
            ("ui-prototyper", uiPrototyper),
            ("webforms-legacy", webformsLegacy),
            ("fullstack-engineer", fullstackEngineer),
            ("TEAM_LEAD_OPTIONAL_GATES", optionalGates),
            ("frontend-mobile-patterns", frontendSkill)
        })
        {
            Assert.True(content.Contains("haspra-sdlc", StringComparison.Ordinal), $"{name} should reference haspra-sdlc.");
            Assert.True(content.Contains("load_sdlc_context", StringComparison.Ordinal), $"{name} should reference load_sdlc_context.");
        }
    }
}
