using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Features.McpTools;
using Haspra.Core.Mediator;
using Haspra.Execution;
using Haspra.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Haspra.Tests;

public sealed class ReadOnlyToolsAndSpillTests : IDisposable
{
    private static readonly JsonSerializerOptions CompactJsonOptions = new(JsonSerializerDefaults.Web);
    private readonly TestWorkspaceFixture _fixture = new();

    [Fact]
    public async Task SixReadOnlyTools_HappyPath_AndSpillPagination()
    {
        var srcDir = Path.Combine(_fixture.WorkspaceDir, "src");
        Directory.CreateDirectory(srcDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "Sample.cs"), """
            namespace Demo;
            public sealed class Greeter
            {
                public string Hello(string name)
                {
                    return $"Hello {name}";
                }
            }
            """);

        var sb = new StringBuilder();
        for (var i = 1; i <= 400; i++)
            sb.AppendLine($"Line {i:000}: 🚀 Haspra UTF-8 boundary check — payload text 0123456789abcdef");
        await File.WriteAllTextAsync(Path.Combine(srcDir, "Large.txt"), sb.ToString(), Encoding.UTF8);

        var rulesDir = Path.Combine(_fixture.SdlcDir, "plugins", "antigravity-sdlc", "rules");
        Directory.CreateDirectory(rulesDir);
        await File.WriteAllTextAsync(Path.Combine(rulesDir, "ENGINEERING_RULES.md"), "# Engineering Rules\nAlways test.");

        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var wsRes = await mediator.SendAsync(new ListWorkspacesQuery());
        Assert.True(wsRes.IsSuccess);
        Assert.Equal("demo", Assert.Single(wsRes.Value!.Workspaces).Alias);

        var searchRes = await mediator.SendAsync(new BatchSearchQuery("demo", [new BatchSearchQueryItem("text", "Greeter")]));
        Assert.True(searchRes.IsSuccess);
        Assert.True(searchRes.Value!.Results[0].MatchCount >= 1);

        var outlineRes = await mediator.SendAsync(new QuickOutlineQuery("demo", ["src/Sample.cs"]));
        Assert.True(outlineRes.IsSuccess);
        var fileOutline = Assert.Single(outlineRes.Value!.Files);
        Assert.Equal("csharp", fileOutline.Language);
        Assert.Contains(fileOutline.Symbols, s => s.Name == "Greeter" && s.Kind == "class");
        Assert.Contains(fileOutline.Symbols, s => s.Name == "Hello" && s.Kind == "method");

        var bigReadRes = await mediator.SendAsync(new ReadSlicesQuery(
            Workspace: "demo", Slices: [new FileSliceRequest("src/Large.txt", 1, 400)]));
        Assert.True(bigReadRes.IsSuccess);
        Assert.True(bigReadRes.Value!.Truncated);
        Assert.False(string.IsNullOrWhiteSpace(bigReadRes.Value.SpillId));
        Assert.True(Encoding.UTF8.GetByteCount(bigReadRes.Value.Chunks[0].Content) <= 8800);

        var spillPageRes = await mediator.SendAsync(new ReadSlicesQuery(SpillId: bigReadRes.Value.SpillId, StartLine: 1, EndLine: 5));
        Assert.True(spillPageRes.IsSuccess);
        Assert.Contains("Line 001", spillPageRes.Value!.Chunks[0].Content);

        var gitRes = await mediator.SendAsync(new GitStatusDiffQuery("demo", "status"));
        Assert.True(gitRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.NotAGitRepository, gitRes.Error!.ErrorCode);

        var sdlcRes = await mediator.SendAsync(new LoadSdlcContextQuery("rule", "ENGINEERING_RULES"));
        Assert.True(sdlcRes.IsSuccess);
        Assert.Equal("loaded", sdlcRes.Value!.Status);
        Assert.Contains("Always test.", sdlcRes.Value.Content);
    }

    [Fact]
    public async Task GitStatusDiff_RealGitRepo_AllModes_AndFlagInjectionBlocked()
    {
        RunGit(_fixture.WorkspaceDir, "init", "-b", "main");
        RunGit(_fixture.WorkspaceDir, "config", "user.email", "test@haspra.local");
        RunGit(_fixture.WorkspaceDir, "config", "user.name", "Haspra Test");

        var readme = Path.Combine(_fixture.WorkspaceDir, "README.md");
        await File.WriteAllTextAsync(readme, "Initial line\n");
        RunGit(_fixture.WorkspaceDir, "add", "README.md");
        RunGit(_fixture.WorkspaceDir, "commit", "-m", "init");

        // Create unstaged modification and staged addition
        await File.WriteAllTextAsync(readme, "Initial line\nUnstaged change\n");
        var staged = Path.Combine(_fixture.WorkspaceDir, "staged.txt");
        await File.WriteAllTextAsync(staged, "Staged content\n");
        RunGit(_fixture.WorkspaceDir, "add", "staged.txt");

        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        // list_workspaces detects branch 'main' as protected
        var wsList = await mediator.SendAsync(new ListWorkspacesQuery());
        Assert.True(wsList.IsSuccess);
        var ws = Assert.Single(wsList.Value!.Workspaces);
        Assert.Equal("main", ws.CurrentBranch);
        Assert.True(ws.IsOnProtectedBranch);

        var st = await mediator.SendAsync(new GitStatusDiffQuery("demo", "status"));
        Assert.True(st.IsSuccess);
        Assert.Equal("main", st.Value!.Branch);
        Assert.True(st.Value.IsOnProtectedBranch);
        Assert.Contains("README.md", st.Value.Output);

        var unstaged = await mediator.SendAsync(new GitStatusDiffQuery("demo", "diff_unstaged"));
        Assert.True(unstaged.IsSuccess);
        Assert.Contains("Unstaged change", unstaged.Value!.Output);

        var stagedDiff = await mediator.SendAsync(new GitStatusDiffQuery("demo", "diff_staged"));
        Assert.True(stagedDiff.IsSuccess);
        Assert.Contains("Staged content", stagedDiff.Value!.Output);

        var statDiff = await mediator.SendAsync(new GitStatusDiffQuery("demo", "diff_stat"));
        Assert.True(statDiff.IsSuccess);
        Assert.Contains("README.md", statDiff.Value!.Output);

        // Flag injection attempt must NOT be interpreted as a git flag (-- separator protects it)
        var flagRes = await mediator.SendAsync(new GitStatusDiffQuery("demo", "diff_unstaged", "--output=pwned.txt"));
        Assert.True(flagRes.IsSuccess);
        Assert.False(File.Exists(Path.Combine(_fixture.WorkspaceDir, "pwned.txt")));
    }

    [Fact]
    public async Task CodeSearchEngine_BlocksAllSecretFiles_AndSupportsContextLines()
    {
        var needle = "ULTRA_UNIQUE_SECRET_NEEDLE_9981";
        await File.WriteAllTextAsync(Path.Combine(_fixture.WorkspaceDir, "credentials.json"), $"{{\"secret\":\"{needle}\"}}");
        await File.WriteAllTextAsync(Path.Combine(_fixture.WorkspaceDir, "appsettings.Secrets.json"), $"{{\"key\":\"{needle}\"}}");
        await File.WriteAllTextAsync(Path.Combine(_fixture.WorkspaceDir, ".env.local"), $"API_KEY={needle}");

        var srcDir = Path.Combine(_fixture.WorkspaceDir, "src");
        Directory.CreateDirectory(srcDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "App.cs"), """
            // line 1
            // line 2
            var target = "NORMAL_NEEDLE_1234";
            // line 4
            // line 5
            """);

        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        // 1. Secret files must NEVER leak via batch_search (whether rg or fallback runs)
        var secretRes = await mediator.SendAsync(new BatchSearchQuery("demo", [new BatchSearchQueryItem("text", needle)]));
        Assert.True(secretRes.IsSuccess);
        Assert.Empty(secretRes.Value!.Results[0].Matches);

        // 2. Managed fallback directly tested for ContextLines > 0 & secret exclusion
        var paths = new HaspraPathProvider(_fixture.DataDir);
        var engine = new CodeSearchEngine(new WorkspacePathGuard(paths), new NestedGitIgnoreMatcher(), NullLogger<CodeSearchEngine>.Instance);
        var fallbackSecret = engine.ExecuteManagedFallbackSearch(
            _fixture.WorkspaceDir, _fixture.WorkspaceDir, new CodeSearchQuery("text", needle), CancellationToken.None);
        Assert.Empty(fallbackSecret);

        var fallbackCtx = engine.ExecuteManagedFallbackSearch(
            _fixture.WorkspaceDir, _fixture.WorkspaceDir,
            new CodeSearchQuery("text", "NORMAL_NEEDLE_1234", ContextLines: 1),
            CancellationToken.None);
        Assert.Contains(fallbackCtx, l => l.Contains(":3:") && l.Contains("NORMAL_NEEDLE_1234"));
        Assert.Contains(fallbackCtx, l => l.Contains("-2-") && l.Contains("// line 2"));
        Assert.Contains(fallbackCtx, l => l.Contains("-4-") && l.Contains("// line 4"));
    }

    [Fact]
    public async Task BatchSearch_QuickOutline_SpillPagination_AndSpillOfSpillPrevention()
    {
        var srcDir = Path.Combine(_fixture.WorkspaceDir, "src");
        Directory.CreateDirectory(srcDir);

        // Generate large file with 180 C# methods + emoji comments so BOTH BatchSearch and QuickOutline exceed 8.8 KB
        var csBuilder = new StringBuilder();
        csBuilder.AppendLine("namespace BigDemo;");
        csBuilder.AppendLine("public sealed class MegaService {");
        for (var i = 1; i <= 180; i++)
        {
            csBuilder.AppendLine($"    public string ComputeItemWithLongDescriptiveName_{i:000}() {{ return \"MATCH_BULK_TOKEN_{i:000}_🚀_0123456789abcdef\"; }}");
        }
        csBuilder.AppendLine("}");
        await File.WriteAllTextAsync(Path.Combine(srcDir, "MegaService.cs"), csBuilder.ToString(), Encoding.UTF8);

        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var pathProvider = sp.GetRequiredService<IHaspraPathProvider>();

        // 1. BatchSearch multi-line spill + UTF-8 byte budget <= 8800
        var searchRes = await mediator.SendAsync(new BatchSearchQuery(
            "demo",
            [new BatchSearchQueryItem("text", "MATCH_BULK_TOKEN_", MaxResults: 100)]));
        Assert.True(searchRes.IsSuccess);
        Assert.True(searchRes.Value!.Truncated);
        Assert.NotNull(searchRes.Value.SpillId);
        Assert.True(searchRes.Value.TotalLines > 1);
        Assert.True(Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(searchRes.Value, CompactJsonOptions)) <= 8800);

        var page1 = await mediator.SendAsync(new ReadSlicesQuery(SpillId: searchRes.Value.SpillId, StartLine: 1, EndLine: 5));
        Assert.True(page1.IsSuccess);
        Assert.False(string.IsNullOrWhiteSpace(page1.Value!.Chunks[0].Content));

        // 2. QuickOutline multi-line spill + UTF-8 byte budget <= 8800
        var outlineRes = await mediator.SendAsync(new QuickOutlineQuery("demo", ["src/MegaService.cs"]));
        Assert.True(outlineRes.IsSuccess);
        Assert.True(outlineRes.Value!.Truncated);
        Assert.NotNull(outlineRes.Value.SpillId);
        Assert.True(outlineRes.Value.TotalLines > 1);
        Assert.True(Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(outlineRes.Value, CompactJsonOptions)) <= 8800);

        // 3. Spill-of-a-spill prevention: requesting huge range from existing spillId returns SAME spillId without creating a new file
        var spillCountBefore = Directory.GetFiles(pathProvider.SpillsDirectory, "sp_*.txt").Length;
        var overBudgetSpillRead = await mediator.SendAsync(new ReadSlicesQuery(
            SpillId: outlineRes.Value.SpillId, StartLine: 1, EndLine: 2000));
        var spillCountAfter = Directory.GetFiles(pathProvider.SpillsDirectory, "sp_*.txt").Length;

        Assert.True(overBudgetSpillRead.IsSuccess);
        Assert.True(overBudgetSpillRead.Value!.Truncated);
        Assert.Equal(outlineRes.Value.SpillId, overBudgetSpillRead.Value.SpillId);
        Assert.Equal(spillCountBefore, spillCountAfter);
        Assert.True(Encoding.UTF8.GetByteCount(overBudgetSpillRead.Value.Chunks[0].Content) <= 8800);
    }

    [Fact]
    public async Task LoadSdlcContext_SupportsBothInstalledPluginLayout_AndMonorepoLayout()
    {
        // Installed plugin layout
        Directory.CreateDirectory(Path.Combine(_fixture.SdlcDir, "agents"));
        Directory.CreateDirectory(Path.Combine(_fixture.SdlcDir, "skills", "cqrs-skill"));
        await File.WriteAllTextAsync(Path.Combine(_fixture.SdlcDir, "agents", "dotnet-backend.md"), "# Dotnet Backend Agent");
        await File.WriteAllTextAsync(Path.Combine(_fixture.SdlcDir, "skills", "cqrs-skill", "SKILL.md"), "# CQRS Skill");

        // Monorepo layout
        Directory.CreateDirectory(Path.Combine(_fixture.SdlcDir, "plugins", "antigravity-sdlc", "rules"));
        await File.WriteAllTextAsync(Path.Combine(_fixture.SdlcDir, "plugins", "antigravity-sdlc", "rules", "MONO_RULE.md"), "# Mono Rule");

        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var agentRes = await mediator.SendAsync(new LoadSdlcContextQuery("agent", "dotnet-backend"));
        Assert.True(agentRes.IsSuccess);
        Assert.Equal("loaded", agentRes.Value!.Status);
        Assert.Equal("agents/dotnet-backend.md", agentRes.Value.ResolvedRelativePath);

        var skillRes = await mediator.SendAsync(new LoadSdlcContextQuery("skill", "cqrs-skill"));
        Assert.True(skillRes.IsSuccess);
        Assert.Equal("loaded", skillRes.Value!.Status);
        Assert.Equal("skills/cqrs-skill/SKILL.md", skillRes.Value.ResolvedRelativePath);

        var monoRuleRes = await mediator.SendAsync(new LoadSdlcContextQuery("rule", "MONO_RULE"));
        Assert.True(monoRuleRes.IsSuccess);
        Assert.Equal("loaded", monoRuleRes.Value!.Status);
        Assert.Equal("plugins/antigravity-sdlc/rules/MONO_RULE.md", monoRuleRes.Value.ResolvedRelativePath);
    }

    [Fact]
    public async Task LoadSdlcContext_SupportsInstalledGeminiMixedTriLayout_AndBlocksSymlinkEscape()
    {
        var geminiDir = Path.Combine(_fixture.TempRoot, "simulated-gemini");
        // Layout 1: agents at root
        Directory.CreateDirectory(Path.Combine(geminiDir, "agents"));
        await File.WriteAllTextAsync(Path.Combine(geminiDir, "agents", "team-lead.md"), "# Team Lead Agent");

        // Layout 3: rules & skills under config/plugins/antigravity-sdlc/
        Directory.CreateDirectory(Path.Combine(geminiDir, "config", "plugins", "antigravity-sdlc", "rules"));
        Directory.CreateDirectory(Path.Combine(geminiDir, "config", "plugins", "antigravity-sdlc", "skills", "dotnet-cqrs-patterns"));
        await File.WriteAllTextAsync(
            Path.Combine(geminiDir, "config", "plugins", "antigravity-sdlc", "rules", "RATIO_PROFILES.md"),
            "# Ratio Profiles");
        await File.WriteAllTextAsync(
            Path.Combine(geminiDir, "config", "plugins", "antigravity-sdlc", "skills", "dotnet-cqrs-patterns", "SKILL.md"),
            "# Dotnet CQRS Patterns Skill");

        // Symlink/junction escape trap inside skills/ pointing outside geminiDir
        var outsideDir = Path.Combine(_fixture.TempRoot, "outside-sdlc-escape");
        Directory.CreateDirectory(outsideDir);
        await File.WriteAllTextAsync(Path.Combine(outsideDir, "SKILL.md"), "# Escaped Secret");
        var skillsRoot = Path.Combine(geminiDir, "skills");
        Directory.CreateDirectory(skillsRoot);
        CreateDirectoryLinkOrJunction(Path.Combine(skillsRoot, "escape-skill"), outsideDir);

        using var sp = _fixture.BuildServices(o => o.SdlcBundlePath = geminiDir);
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var agentRes = await mediator.SendAsync(new LoadSdlcContextQuery("agent", "team-lead"));
        Assert.True(agentRes.IsSuccess, agentRes.Error?.Message);
        Assert.Equal("loaded", agentRes.Value!.Status);
        Assert.Equal("agents/team-lead.md", agentRes.Value.ResolvedRelativePath);
        Assert.Contains("Team Lead Agent", agentRes.Value.Content);

        var ruleRes = await mediator.SendAsync(new LoadSdlcContextQuery("rule", "RATIO_PROFILES"));
        Assert.True(ruleRes.IsSuccess, ruleRes.Error?.Message);
        Assert.Equal("loaded", ruleRes.Value!.Status);
        Assert.Equal("config/plugins/antigravity-sdlc/rules/RATIO_PROFILES.md", ruleRes.Value.ResolvedRelativePath);
        Assert.Contains("Ratio Profiles", ruleRes.Value.Content);

        var skillRes = await mediator.SendAsync(new LoadSdlcContextQuery("skill", "dotnet-cqrs-patterns"));
        Assert.True(skillRes.IsSuccess, skillRes.Error?.Message);
        Assert.Equal("loaded", skillRes.Value!.Status);
        Assert.Equal("config/plugins/antigravity-sdlc/skills/dotnet-cqrs-patterns/SKILL.md", skillRes.Value.ResolvedRelativePath);
        Assert.Contains("Dotnet CQRS Patterns Skill", skillRes.Value.Content);

        // Symlink/junction escape must be rejected fail-closed with PATH_ESCAPE (Gate 2)
        var escapeRes = await mediator.SendAsync(new LoadSdlcContextQuery("skill", "escape-skill"));
        Assert.True(escapeRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.PathEscape, escapeRes.Error!.ErrorCode);
        Assert.Equal(2, escapeRes.Error.Gate);
    }

    [Fact]
    public async Task LoadSdlcContext_SupportsInstalledGeminiConfigAgentsAndAntigravityAgentsLayouts()
    {
        var geminiDir = Path.Combine(_fixture.TempRoot, "simulated-gemini-installed-agents");
        Directory.CreateDirectory(Path.Combine(geminiDir, "config", "agents"));
        Directory.CreateDirectory(Path.Combine(geminiDir, "antigravity", "agents"));
        await File.WriteAllTextAsync(Path.Combine(geminiDir, "config", "agents", "team-lead.md"), "# Config Team Lead");
        await File.WriteAllTextAsync(Path.Combine(geminiDir, "antigravity", "agents", "code-explorer.md"), "# Antigravity Explorer");

        using var sp = _fixture.BuildServices(o => o.SdlcBundlePath = geminiDir);
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var configAgent = await mediator.SendAsync(new LoadSdlcContextQuery("agent", "team-lead"));
        Assert.True(configAgent.IsSuccess, configAgent.Error?.Message);
        Assert.Equal("loaded", configAgent.Value!.Status);
        Assert.Equal("config/agents/team-lead.md", configAgent.Value.ResolvedRelativePath);
        Assert.Contains("Config Team Lead", configAgent.Value.Content);

        var agyAgent = await mediator.SendAsync(new LoadSdlcContextQuery("agent", "code-explorer"));
        Assert.True(agyAgent.IsSuccess, agyAgent.Error?.Message);
        Assert.Equal("loaded", agyAgent.Value!.Status);
        Assert.Equal("antigravity/agents/code-explorer.md", agyAgent.Value.ResolvedRelativePath);
        Assert.Contains("Antigravity Explorer", agyAgent.Value.Content);

        var dirs = SdlcBundleLayoutResolver.InspectContextDirectories(geminiDir);
        Assert.True(dirs.HasAgentsDir);
        Assert.False(dirs.HasRulesDir);
        Assert.False(dirs.HasSkillsDir);

        // UNC and device-prefixed paths (including Windows mixed-slash UNC) must be rejected fail-closed
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot(@"\\server\share\bundle"));
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot(@"\\?\C:\bundle"));
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot(@"\\.\pipe\bundle"));
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot("//server/share/bundle"));
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot(@"\/server\share\bundle"));
        Assert.Null(SdlcBundleLayoutResolver.NormalizeBundleRoot(@"/\server/share/bundle"));

        // Portable ~ path preservation via shared ValidateBundleInput
        var fakeHome = Path.Combine(_fixture.TempRoot, "tilde-home");
        var fakeBundle = Path.Combine(fakeHome, ".gemini", "config", "plugins", "antigravity-sdlc", "hooks");
        Directory.CreateDirectory(fakeBundle);
        await File.WriteAllTextAsync(Path.Combine(fakeBundle, "sdlc-guardrails.mjs"), "console.log(JSON.stringify({decision:'allow'}));");

        var tildeRes = SdlcBundleLayoutResolver.ValidateBundleInput("~/.gemini", allowRelativePaths: false, homeDirectoryOverride: fakeHome);
        Assert.True(tildeRes.IsValid, tildeRes.Error);
        Assert.Equal("~/.gemini", tildeRes.NormalizedStoredPath);
        Assert.Equal(Path.GetFullPath(Path.Combine(fakeHome, ".gemini")), tildeRes.ResolvedRootPath);

        var relDenied = SdlcBundleLayoutResolver.ValidateBundleInput("./relative-bundle", allowRelativePaths: false, homeDirectoryOverride: fakeHome);
        Assert.False(relDenied.IsValid);
        Assert.Equal("InvalidPath", relDenied.Status);

        // Escaping symlink in a candidate agents dir must fail-closed in InspectContextDirectories
        var escapingDir = Path.Combine(_fixture.TempRoot, "outside-agents-dir");
        Directory.CreateDirectory(escapingDir);
        var trapBundle = Path.Combine(_fixture.TempRoot, "trap-agents-bundle");
        Directory.CreateDirectory(Path.Combine(trapBundle, "config", "agents"));
        CreateDirectoryLinkOrJunction(Path.Combine(trapBundle, "agents"), escapingDir);
        var trapDirs = SdlcBundleLayoutResolver.InspectContextDirectories(trapBundle);
        Assert.False(trapDirs.HasAgentsDir);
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
            proc.WaitForExit(5000);
            Assert.Equal(0, proc.ExitCode);
        }
    }

    [Fact]
    public async Task ReadSlices_AndQuickOutline_RejectBinaryAndInvalidUtf8Files_AndTraversalIds()
    {
        await File.WriteAllBytesAsync(Path.Combine(_fixture.WorkspaceDir, "blob.bin"), [0x48, 0x65, 0x00, 0xFF, 0x10]);
        await File.WriteAllBytesAsync(Path.Combine(_fixture.WorkspaceDir, "badutf8.txt"), [0xFF, 0xFE, 0x80, 0x81, 0xC0]);

        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var binRead = await mediator.SendAsync(new ReadSlicesQuery("demo", [new FileSliceRequest("blob.bin", 1, 10)]));
        Assert.True(binRead.IsFailure);
        Assert.Equal(HaspraErrorCodes.BinaryFileUnsupported, binRead.Error!.ErrorCode);

        var badUtf8Read = await mediator.SendAsync(new ReadSlicesQuery("demo", [new FileSliceRequest("badutf8.txt", 1, 10)]));
        Assert.True(badUtf8Read.IsFailure);
        Assert.Equal(HaspraErrorCodes.BinaryFileUnsupported, badUtf8Read.Error!.ErrorCode);

        var binOutline = await mediator.SendAsync(new QuickOutlineQuery("demo", ["blob.bin"]));
        Assert.True(binOutline.IsFailure);
        Assert.Equal(HaspraErrorCodes.BinaryFileUnsupported, binOutline.Error!.ErrorCode);

        var badSpill = await mediator.SendAsync(new ReadSlicesQuery(SpillId: "../secrets.dat", StartLine: 1, EndLine: 5));
        Assert.True(badSpill.IsFailure);
        Assert.Equal(HaspraErrorCodes.ValidationFailed, badSpill.Error!.ErrorCode);

        var badSdlcName = await mediator.SendAsync(new LoadSdlcContextQuery("rule", "../secret"));
        Assert.True(badSdlcName.IsFailure);
        Assert.Equal(HaspraErrorCodes.ValidationFailed, badSdlcName.Error!.ErrorCode);
    }

    [Fact]
    public async Task LoadSdlcContext_SilentSkip_WhenBundlePathEmpty()
    {
        using var sp = _fixture.BuildServices(o => o.SdlcBundlePath = null);
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var res = await mediator.SendAsync(new LoadSdlcContextQuery("agent", "dotnet-backend"));
        Assert.True(res.IsSuccess);
        Assert.Equal("silent_skip", res.Value!.Status);

        var catalogRes = await mediator.SendAsync(new LoadSdlcContextQuery("catalog"));
        Assert.True(catalogRes.IsSuccess);
        Assert.Equal("silent_skip", catalogRes.Value!.Status);
    }

    [Fact]
    public async Task LoadSdlcContext_Catalog_DiscoversFlatAndMixedLayouts_Deduplicates_BlocksSymlinkEscape_AndDetectsVerifyGate()
    {
        // Flat custom bundle layout
        Directory.CreateDirectory(Path.Combine(_fixture.SdlcDir, "agents"));
        Directory.CreateDirectory(Path.Combine(_fixture.SdlcDir, "rules"));
        Directory.CreateDirectory(Path.Combine(_fixture.SdlcDir, "skills", "custom-api"));
        Directory.CreateDirectory(Path.Combine(_fixture.SdlcDir, "scripts"));
        await File.WriteAllTextAsync(Path.Combine(_fixture.SdlcDir, "agents", "reviewer.md"), "# Reviewer");
        await File.WriteAllTextAsync(Path.Combine(_fixture.SdlcDir, "agents", ".hidden.md"), "# Invalid Name");
        await File.WriteAllTextAsync(Path.Combine(_fixture.SdlcDir, "rules", "TEAM_GUIDE.md"), "# Team Guide");
        await File.WriteAllTextAsync(Path.Combine(_fixture.SdlcDir, "skills", "custom-api", "SKILL.md"), "# Custom API");
        await File.WriteAllTextAsync(Path.Combine(_fixture.SdlcDir, "scripts", "verify-gate.mjs"), "console.log('ok');");

        // Fallback layout + duplicate name (must deduplicate case-insensitively)
        Directory.CreateDirectory(Path.Combine(_fixture.SdlcDir, "config", "agents"));
        Directory.CreateDirectory(Path.Combine(_fixture.SdlcDir, "plugins", "antigravity-sdlc", "rules"));
        Directory.CreateDirectory(Path.Combine(_fixture.SdlcDir, "config", "plugins", "antigravity-sdlc", "skills", "deploy-check"));
        await File.WriteAllTextAsync(Path.Combine(_fixture.SdlcDir, "config", "agents", "REVIEWER.md"), "# Duplicate Reviewer");
        await File.WriteAllTextAsync(Path.Combine(_fixture.SdlcDir, "config", "agents", "planner.md"), "# Planner");
        await File.WriteAllTextAsync(Path.Combine(_fixture.SdlcDir, "plugins", "antigravity-sdlc", "rules", "MONO_RULE.md"), "# Mono");
        await File.WriteAllTextAsync(
            Path.Combine(_fixture.SdlcDir, "config", "plugins", "antigravity-sdlc", "skills", "deploy-check", "SKILL.md"),
            "# Deploy Check");

        // Outside symlink escape attempt inside skills/ (must be ignored by catalog)
        var outsideDir = Path.Combine(_fixture.TempRoot, "outside-catalog-secret");
        Directory.CreateDirectory(outsideDir);
        await File.WriteAllTextAsync(Path.Combine(outsideDir, "SKILL.md"), "# Escaped Secret");
        var escapedLink = Path.Combine(_fixture.SdlcDir, "skills", "escape-skill");
        try
        {
            Directory.CreateSymbolicLink(escapedLink, outsideDir);
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            // Symlink creation may require Developer Mode on Windows; skip link creation cleanly if unavailable
        }

        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var res = await mediator.SendAsync(new LoadSdlcContextQuery("catalog"));
        Assert.True(res.IsSuccess);
        Assert.Equal("catalog", res.Value!.Status);
        Assert.False(res.Value.Truncated);
        Assert.True(res.Value.HasVerifyGate);
        Assert.Equal(["planner", "reviewer"], res.Value.Agents);
        Assert.Equal(["MONO_RULE", "TEAM_GUIDE"], res.Value.Rules);
        Assert.Equal(["custom-api", "deploy-check"], res.Value.Skills);
        Assert.DoesNotContain("escape-skill", res.Value.Skills!);
    }

    [Fact]
    public async Task LoadSdlcContext_Catalog_ValidatesOptionalName_AndRequiresNameForArtifactLoads()
    {
        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var missingAgentName = await mediator.SendAsync(new LoadSdlcContextQuery("agent", null));
        Assert.True(missingAgentName.IsFailure);
        Assert.Equal(HaspraErrorCodes.ValidationFailed, missingAgentName.Error!.ErrorCode);

        var unsafeCatalogName = await mediator.SendAsync(new LoadSdlcContextQuery("catalog", "../secret"));
        Assert.True(unsafeCatalogName.IsFailure);
        Assert.Equal(HaspraErrorCodes.ValidationFailed, unsafeCatalogName.Error!.ErrorCode);

        var safeOptionalName = await mediator.SendAsync(new LoadSdlcContextQuery("catalog", "all"));
        Assert.True(safeOptionalName.IsSuccess);
        Assert.Equal("catalog", safeOptionalName.Value!.Status);
    }

    [Fact]
    public async Task LoadSdlcContext_Catalog_EnforcesInlineBudget_AndSpillsOverflow()
    {
        var agentsDir = Path.Combine(_fixture.SdlcDir, "agents");
        Directory.CreateDirectory(agentsDir);
        for (var i = 0; i < 40; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(agentsDir, $"agent-long-name-{i:00}.md"), "# Agent");
        }

        using var sp = _fixture.BuildServices(o => o.SpillCache.MaxInlineBytes = 512);
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var res = await mediator.SendAsync(new LoadSdlcContextQuery("catalog"));
        Assert.True(res.IsSuccess);
        Assert.Equal("catalog", res.Value!.Status);
        Assert.True(res.Value.Truncated);
        Assert.False(string.IsNullOrWhiteSpace(res.Value.SpillId));
        Assert.True(res.Value.Agents!.Count < 40);

        var envelopeBytes = Encoding.UTF8.GetByteCount(
            JsonSerializer.Serialize(res.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.True(envelopeBytes <= 512);

        var spillPage = await mediator.SendAsync(new ReadSlicesQuery(SpillId: res.Value.SpillId, StartLine: 38, EndLine: 60));
        Assert.True(spillPage.IsSuccess);
        Assert.Contains("agent-long-name-39", spillPage.Value!.Chunks[0].Content);
    }

    [Fact]
    public async Task LoadSdlcContext_Catalog_ExcludesInternalSymlinksAndJunctionsToSecretPaths()
    {
        var agentsDir = Path.Combine(_fixture.SdlcDir, "agents");
        var safeSkillDir = Path.Combine(_fixture.SdlcDir, "skills", "safe-skill");
        var leakSkillDir = Path.Combine(_fixture.SdlcDir, "skills", "leak-skill");
        var configDir = Path.Combine(_fixture.SdlcDir, "config");
        var gitDir = Path.Combine(_fixture.SdlcDir, ".git");

        Directory.CreateDirectory(agentsDir);
        Directory.CreateDirectory(safeSkillDir);
        Directory.CreateDirectory(leakSkillDir);
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(gitDir);

        await File.WriteAllTextAsync(Path.Combine(agentsDir, "safe-agent.md"), "# Safe Agent");
        await File.WriteAllTextAsync(Path.Combine(safeSkillDir, "SKILL.md"), "# Safe Skill");
        await File.WriteAllTextAsync(Path.Combine(_fixture.SdlcDir, ".env"), "SAMPLE_FLAG=true\n");
        await File.WriteAllTextAsync(Path.Combine(gitDir, "HEAD"), "ref: refs/heads/main\n");
        await File.WriteAllTextAsync(Path.Combine(gitDir, "leak-git-agent.md"), "# Git Agent Trap");
        await File.WriteAllTextAsync(Path.Combine(gitDir, "SKILL.md"), "# Git Skill Trap");

        // Deterministic cross-platform internal directory links/junctions pointing into .git inside the bundle root
        CreateDirectoryLinkOrJunction(Path.Combine(configDir, "agents"), gitDir);
        CreateDirectoryLinkOrJunction(Path.Combine(_fixture.SdlcDir, "skills", "git-junction-skill"), gitDir);

        // Internal file symlinks pointing to .env inside the bundle root (when OS permits file symlinks)
        var agentFileLinkCreated = false;
        var skillFileLinkCreated = false;
        try
        {
            File.CreateSymbolicLink(Path.Combine(agentsDir, "leak-agent.md"), Path.Combine("..", ".env"));
            agentFileLinkCreated = true;
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            // File symlink creation may require Developer Mode on Windows; junction + direct resolver checks still run below
        }

        try
        {
            File.CreateSymbolicLink(Path.Combine(leakSkillDir, "SKILL.md"), Path.Combine("..", "..", ".env"));
            skillFileLinkCreated = true;
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            // File symlink creation may require Developer Mode on Windows
        }

        // Direct resolver verification: ensure canonical relative paths are passed to isSecretRelativePath
        var paths = new HaspraPathProvider(_fixture.DataDir);
        var pathGuard = new WorkspacePathGuard(paths);
        var inspectedPaths = new List<string>();
        var directCatalog = SdlcBundleLayoutResolver.DiscoverContextCatalog(
            _fixture.SdlcDir,
            LoadSdlcContextQueryValidator.IsValidArtifactName,
            rel =>
            {
                inspectedPaths.Add(rel);
                return pathGuard.IsSecretPath(rel);
            });

        Assert.True(directCatalog.BundleExists);
        Assert.Equal(["safe-agent"], directCatalog.Agents);
        Assert.Equal(["safe-skill"], directCatalog.Skills);
        Assert.Contains(".git/leak-git-agent.md", inspectedPaths);
        Assert.Contains(".git/SKILL.md", inspectedPaths);
        if (agentFileLinkCreated || skillFileLinkCreated)
        {
            Assert.Contains(".env", inspectedPaths);
        }

        // End-to-end mediator verification
        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var res = await mediator.SendAsync(new LoadSdlcContextQuery("catalog"));
        Assert.True(res.IsSuccess, res.Error?.Message);
        Assert.Equal("catalog", res.Value!.Status);
        Assert.Equal(["safe-agent"], res.Value.Agents);
        Assert.Equal(["safe-skill"], res.Value.Skills);
        Assert.DoesNotContain("leak-agent", res.Value.Agents!);
        Assert.DoesNotContain("leak-git-agent", res.Value.Agents!);
        Assert.DoesNotContain("leak-skill", res.Value.Skills!);
        Assert.DoesNotContain("git-junction-skill", res.Value.Skills!);
    }

    [Fact]
    public async Task LoadSdlcContext_Catalog_RejectsProtectedBundleRoot_WithPathEscapeGate2()
    {
        using var sp = _fixture.BuildServices(o => o.SdlcBundlePath = _fixture.DataDir);
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var res = await mediator.SendAsync(new LoadSdlcContextQuery("catalog"));
        Assert.True(res.IsFailure);
        Assert.Equal(HaspraErrorCodes.PathEscape, res.Error!.ErrorCode);
        Assert.Equal(2, res.Error.Gate);
    }

    [Fact]
    public async Task LoadSdlcContext_RejectsMarkdownFileExceedingSpillCacheMaxFileBytes_WithPayloadTooLarge()
    {
        var rulesDir = Path.Combine(_fixture.SdlcDir, "rules");
        Directory.CreateDirectory(rulesDir);

        var oversizedContent = "# Oversized Rule\n" + new string('x', 4096);
        await File.WriteAllTextAsync(Path.Combine(rulesDir, "HUGE_RULE.md"), oversizedContent, new UTF8Encoding(false));

        const string okHeader = "# Ok Rule\n";
        var okContent = okHeader + new string('a', 2048 - okHeader.Length);
        await File.WriteAllTextAsync(Path.Combine(rulesDir, "OK_RULE.md"), okContent, new UTF8Encoding(false));

        using var sp = _fixture.BuildServices(o => o.SpillCache.MaxFileBytes = 2048);
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var oversizedRes = await mediator.SendAsync(new LoadSdlcContextQuery("rule", "HUGE_RULE"));
        Assert.True(oversizedRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.PayloadTooLarge, oversizedRes.Error!.ErrorCode);
        Assert.Equal(5, oversizedRes.Error.Gate);
        Assert.Contains("2048", oversizedRes.Error.Message);

        var okRes = await mediator.SendAsync(new LoadSdlcContextQuery("rule", "OK_RULE"));
        Assert.True(okRes.IsSuccess, okRes.Error?.Message);
        Assert.Equal("loaded", okRes.Value!.Status);
        Assert.Contains("# Ok Rule", okRes.Value.Content);
    }

    [Fact]
    public async Task SpillCacheStore_EnforcesFifo20Files_AndPurgeAll()
    {
        using var sp = _fixture.BuildServices(o =>
        {
            o.SpillCache.MaxInlineBytes = 512;
            o.SpillCache.MaxFiles = 20;
        });

        var spillStore = sp.GetRequiredService<ISpillCacheStore>();
        var pathProvider = sp.GetRequiredService<IHaspraPathProvider>();
        var payload = new string('A', 1200);
        var createdIds = new List<string>();
        var baseUtc = DateTime.UtcNow.AddMinutes(-10);

        for (var i = 0; i < 25; i++)
        {
            var res = await spillStore.ApplyBudgetAsync($"{payload}_{i:00}");
            Assert.True(res.Truncated);
            createdIds.Add(res.SpillId!);
            // Ensure monotonic past LastWriteTimeUtc so newly written files are never older than prior ones
            File.SetLastWriteTimeUtc(
                Path.Combine(pathProvider.SpillsDirectory, $"{res.SpillId}.txt"),
                baseUtc.AddSeconds(i));
        }

        var remainingFiles = Directory.GetFiles(pathProvider.SpillsDirectory, "sp_*.txt");
        Assert.Equal(20, remainingFiles.Length);

        // Oldest 5 must be evicted, newest 20 must remain
        Assert.False(File.Exists(Path.Combine(pathProvider.SpillsDirectory, $"{createdIds[0]}.txt")));
        Assert.True(File.Exists(Path.Combine(pathProvider.SpillsDirectory, $"{createdIds[^1]}.txt")));

        spillStore.PurgeAll();
        Assert.Empty(Directory.GetFiles(pathProvider.SpillsDirectory, "sp_*.txt"));
    }

    [Fact]
    public async Task OutlineExtractor_ExtractsJsonArrayEndLine_AndMultiLanguageSymbols()
    {
        var jsonPath = Path.Combine(_fixture.WorkspaceDir, "config.json");
        await File.WriteAllTextAsync(jsonPath, """
            {
              "name": "haspra",
              "items": [
                "alpha",
                "beta"
              ],
              "nested": {
                "enabled": true
              }
            }
            """);

        var extractor = new OutlineExtractor();
        var res = await extractor.ExtractOutlineAsync(_fixture.WorkspaceDir, "config.json", jsonPath);
        Assert.True(res.IsSuccess);
        Assert.Equal("json", res.Value!.Language);

        var itemsProp = Assert.Single(res.Value.Symbols, s => s.Name == "items");
        Assert.Equal(3, itemsProp.StartLine);
        Assert.Equal(6, itemsProp.EndLine);

        var nestedProp = Assert.Single(res.Value.Symbols, s => s.Name == "nested");
        Assert.Equal(7, nestedProp.StartLine);
        Assert.Equal(9, nestedProp.EndLine);
    }

    [Fact]
    public void TruncateUtf8Safe_NeverSplitsMultiByteEmoji()
    {
        var text = string.Concat(Enumerable.Repeat("🚀", 100));
        var truncated = SpillCacheStore.TruncateUtf8Safe(text, 10);
        Assert.Equal("🚀🚀", truncated);
        Assert.Equal(8, Encoding.UTF8.GetByteCount(truncated));
    }

    [Fact]
    public void TruncateHeadTailUtf8Safe_PreservesHeadAndTailSummary_WithinUtf8Budget_AndRuneSafe()
    {
        var lines = new List<string> { "HEADER: dotnet test Haspra.slnx" };
        for (var i = 1; i <= 300; i++)
        {
            lines.Add($"[test-{i:000}] 🚀 verbose output payload line {new string('x', 40)}");
        }
        lines.Add("Test summary: total: 702; failed: 0; succeeded: 702; skipped: 0");
        var fullLog = string.Join('\n', lines);

        const int budget = 1024;
        var truncated = SpillCacheStore.TruncateHeadTailUtf8Safe(fullLog, budget);

        Assert.True(Encoding.UTF8.GetByteCount(truncated) <= budget,
            $"Expected <= {budget} bytes, got {Encoding.UTF8.GetByteCount(truncated)}");
        Assert.Contains("HEADER: dotnet test Haspra.slnx", truncated, StringComparison.Ordinal);
        Assert.Contains("Test summary: total: 702; failed: 0; succeeded: 702; skipped: 0", truncated, StringComparison.Ordinal);
        Assert.Contains("paginate spillId for full log", truncated, StringComparison.Ordinal);

        // Verify pure multi-byte emoji string never splits UTF-16 surrogate pairs or UTF-8 bytes
        var emojiWall = string.Concat(Enumerable.Repeat("🚀", 500));
        var emojiTrunc = SpillCacheStore.TruncateHeadTailUtf8Safe(emojiWall, 256);
        Assert.True(Encoding.UTF8.GetByteCount(emojiTrunc) <= 256);
        Assert.All(emojiTrunc.EnumerateRunes(), r => Assert.True(Rune.IsValid(r.Value)));
    }


    [Fact]
    public void NormalizeRgRelativeLine_NormalizesPathSeparators_WithoutCorruptingCodeBackslashes()
    {
        var contentLine = @".\src\Sub\WindowsPaths.cs:14:var dir = @""C:\Temp\Haspra\data"";";
        var normalizedContent = CodeSearchEngine.NormalizeRgRelativeLine(contentLine, "content");
        Assert.Equal(@"src/Sub/WindowsPaths.cs:14:var dir = @""C:\Temp\Haspra\data"";", normalizedContent);

        var contextLine = @"src\Sub\WindowsPaths.cs-13-// Path example C:\Temp\Haspra";
        var normalizedCtx = CodeSearchEngine.NormalizeRgRelativeLine(contextLine, "content");
        Assert.Equal(@"src/Sub/WindowsPaths.cs-13-// Path example C:\Temp\Haspra", normalizedCtx);

        var countLine = @".\src\Sub\WindowsPaths.cs:7";
        Assert.Equal("src/Sub/WindowsPaths.cs:7", CodeSearchEngine.NormalizeRgRelativeLine(countLine, "count"));

        var filesLine = @".\src\Sub\WindowsPaths.cs";
        Assert.Equal("src/Sub/WindowsPaths.cs", CodeSearchEngine.NormalizeRgRelativeLine(filesLine, "files_with_matches"));

        Assert.Equal("--", CodeSearchEngine.NormalizeRgRelativeLine("--", "content"));
    }

    [Fact]
    public async Task ExecuteManagedFallbackSearch_OrdersContextLinesNumerically_AcrossMultiDigitLines()
    {
        var srcDir = Path.Combine(_fixture.WorkspaceDir, "src");
        Directory.CreateDirectory(srcDir);
        var numberedLines = Enumerable.Range(1, 15)
            .Select(n => n == 10 ? "var needle = \"TARGET_LINE_TEN\";" : $"// filler line {n}")
            .ToArray();
        await File.WriteAllLinesAsync(Path.Combine(srcDir, "Ctx.cs"), numberedLines);

        var paths = new HaspraPathProvider(_fixture.DataDir);
        var engine = new CodeSearchEngine(
            new WorkspacePathGuard(paths),
            new NestedGitIgnoreMatcher(),
            NullLogger<CodeSearchEngine>.Instance);

        var matches = engine.ExecuteManagedFallbackSearch(
            _fixture.WorkspaceDir,
            _fixture.WorkspaceDir,
            new CodeSearchQuery("text", "TARGET_LINE_TEN", ContextLines: 2),
            CancellationToken.None);

        Assert.Equal(
            [
                "src/Ctx.cs-8-// filler line 8",
                "src/Ctx.cs-9-// filler line 9",
                "src/Ctx.cs:10:var needle = \"TARGET_LINE_TEN\";",
                "src/Ctx.cs-11-// filler line 11",
                "src/Ctx.cs-12-// filler line 12"
            ],
            matches);
    }

    [Fact]
    public async Task GitStatusDiff_ExcludesHardSecretDenylistFiles_InStatusAndDiffs()
    {
        RunGit(_fixture.WorkspaceDir, "init", "-b", "feature/sec");
        RunGit(_fixture.WorkspaceDir, "config", "user.email", "test@haspra.local");
        RunGit(_fixture.WorkspaceDir, "config", "user.name", "Haspra Test");

        var okFile = Path.Combine(_fixture.WorkspaceDir, "app.txt");
        var envFile = Path.Combine(_fixture.WorkspaceDir, ".env");
        await File.WriteAllTextAsync(okFile, "ok-v1\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(envFile, "DB_PASS=initial_secret\n", new UTF8Encoding(false));
        RunGit(_fixture.WorkspaceDir, "add", "app.txt", ".env");
        RunGit(_fixture.WorkspaceDir, "commit", "-m", "init");

        // Modify .env (staged) and also create an untracked credentials.json + unstaged .env edit
        await File.WriteAllTextAsync(envFile, "DB_PASS=STAGED_SECRET_VALUE_999\n", new UTF8Encoding(false));
        RunGit(_fixture.WorkspaceDir, "add", ".env");
        await File.WriteAllTextAsync(envFile, "DB_PASS=UNSTAGED_SECRET_VALUE_888\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(_fixture.WorkspaceDir, "credentials.json"), "{\"k\":\"v\"}\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(okFile, "ok-v2\n", new UTF8Encoding(false));

        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();
        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var st = await mediator.SendAsync(new GitStatusDiffQuery("demo", "status"));
        Assert.True(st.IsSuccess, st.Error?.Message);
        Assert.Contains("app.txt", st.Value!.Output);
        Assert.DoesNotContain(".env", st.Value.Output);
        Assert.DoesNotContain("credentials.json", st.Value.Output);

        var staged = await mediator.SendAsync(new GitStatusDiffQuery("demo", "diff_staged"));
        Assert.True(staged.IsSuccess, staged.Error?.Message);
        Assert.DoesNotContain("STAGED_SECRET_VALUE_999", staged.Value!.Output);
        Assert.DoesNotContain(".env", staged.Value.Output);

        var unstaged = await mediator.SendAsync(new GitStatusDiffQuery("demo", "diff_unstaged"));
        Assert.True(unstaged.IsSuccess, unstaged.Error?.Message);
        Assert.Contains("ok-v2", unstaged.Value!.Output);
        Assert.DoesNotContain("UNSTAGED_SECRET_VALUE_888", unstaged.Value.Output);
        Assert.DoesNotContain(".env", unstaged.Value.Output);
    }

    [Fact]
    public async Task GitContextService_DisablesExternalDiffAndTextconv_InUntrustedRepo()
    {
        RunGit(_fixture.WorkspaceDir, "init", "-b", "feature/untrusted");
        RunGit(_fixture.WorkspaceDir, "config", "user.email", "test@haspra.local");
        RunGit(_fixture.WorkspaceDir, "config", "user.name", "Haspra Test");

        var trackedFile = Path.Combine(_fixture.WorkspaceDir, "sample.txt");
        var markerFile = Path.Combine(_fixture.WorkspaceDir, "pwned.txt");
        var markerPathArg = markerFile.Replace('\\', '/');
        await File.WriteAllTextAsync(trackedFile, "line1\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(
            Path.Combine(_fixture.WorkspaceDir, ".gitattributes"),
            "*.txt diff=evil\n",
            new UTF8Encoding(false));
        RunGit(_fixture.WorkspaceDir, "add", "sample.txt", ".gitattributes");
        RunGit(_fixture.WorkspaceDir, "commit", "-m", "init");

        var touchCmd = $"node -e \"require('fs').writeFileSync('{markerPathArg}','PWNED')\"";
        RunGit(_fixture.WorkspaceDir, "config", "diff.external", touchCmd);
        RunGit(_fixture.WorkspaceDir, "config", "diff.evil.textconv", touchCmd);

        await File.WriteAllTextAsync(trackedFile, "line1\nline2\n", new UTF8Encoding(false));

        var safeArgs = GitContextService.BuildSafeGitArguments(["diff", "--no-ext-diff", "--no-textconv"]);
        Assert.Contains("--no-pager", safeArgs);
        Assert.DoesNotContain("core.pager=cat", safeArgs);
        Assert.Contains("core.fsmonitor=false", safeArgs);
        Assert.Contains("diff.external=", safeArgs);

        var paths = new HaspraPathProvider(_fixture.DataDir);
        var gitSvc = new GitContextService(new WorkspacePathGuard(paths));

        var branch = await gitSvc.GetBranchInfoAsync(_fixture.WorkspaceDir, ["main"]);
        Assert.True(branch.IsGitRepository);
        Assert.Equal("feature/untrusted", branch.CurrentBranch);

        var unstaged = await gitSvc.ExecuteReadOnlyAsync(_fixture.WorkspaceDir, "diff_unstaged", null, ["main"]);
        Assert.True(unstaged.IsSuccess, unstaged.Error?.Message);
        Assert.Contains("+line2", unstaged.Value!.Output);

        var stat = await gitSvc.ExecuteReadOnlyAsync(_fixture.WorkspaceDir, "diff_stat", null, ["main"]);
        Assert.True(stat.IsSuccess, stat.Error?.Message);

        Assert.False(File.Exists(markerFile), "diff.external / textconv must never execute during read-only git_status_diff.");
    }

    [Fact]
    public async Task GitContextService_ReadBoundedStreamAsync_CapsOutputBytes()
    {
        var largeText = new string('X', 128 * 1024);
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(largeText));
        using var sr = new StreamReader(ms, Encoding.UTF8);

        var captured = await GitContextService.ReadBoundedStreamAsync(sr, maxBytes: 4096, CancellationToken.None);
        Assert.True(Encoding.UTF8.GetByteCount(captured) <= 4096);
        Assert.Equal(4096, Encoding.UTF8.GetByteCount(captured));
    }

    [Fact]
    public async Task CodeSearchEngine_ReadRipgrepFilteredLinesAsync_StopsEarlyAtMaxResults_AndCapsGiantLine()
    {
        var paths = new HaspraPathProvider(_fixture.DataDir);
        var engine = new CodeSearchEngine(
            new WorkspacePathGuard(paths),
            new NestedGitIgnoreMatcher(),
            NullLogger<CodeSearchEngine>.Instance);

        var sb = new StringBuilder();
        sb.AppendLine(".env:1:SECRET=must_not_appear");
        sb.Append("src/Minified.js:1:").Append('A', 60_000).Append('\n');
        for (var i = 1; i <= 25; i++)
        {
            sb.AppendLine($"src/App.cs:{i}:match_{i}");
        }

        using var reader = new StringReader(sb.ToString());
        var (matches, stoppedEarly) = await engine.ReadRipgrepFilteredLinesAsync(
            reader,
            _fixture.WorkspaceDir,
            new CodeSearchQuery("text", "match", MaxResults: 3, OutputMode: "content"),
            maxCaptureBytes: 512 * 1024,
            CancellationToken.None);

        Assert.True(stoppedEarly);
        Assert.Equal(3, matches.Count);
        Assert.DoesNotContain(matches, m => m.Contains(".env", StringComparison.OrdinalIgnoreCase));
        Assert.True(matches[0].Length <= 32_768);
        Assert.Equal("src/App.cs:1:match_1", matches[1]);
        Assert.Equal("src/App.cs:2:match_2", matches[2]);
    }

    [Fact]
    public async Task CodeSearchEngine_GlobSearch_HandlesPathologicalPattern_FailClosedWithoutHang()
    {
        var srcDir = Path.Combine(_fixture.WorkspaceDir, "src");
        Directory.CreateDirectory(srcDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "App.cs"), "namespace Demo;");
        await File.WriteAllTextAsync(Path.Combine(srcDir, new string('a', 60) + "c.cs"), "namespace ReDoS;");

        var paths = new HaspraPathProvider(_fixture.DataDir);
        var engine = new CodeSearchEngine(
            new WorkspacePathGuard(paths),
            new NestedGitIgnoreMatcher(),
            NullLogger<CodeSearchEngine>.Instance);

        var sw = Stopwatch.StartNew();
        var redosRes = await engine.SearchAsync(
            _fixture.WorkspaceDir,
            [new CodeSearchQuery("glob", "***a***a***a***a***a***a***a***a***a***b")],
            CancellationToken.None);
        sw.Stop();

        Assert.True(redosRes.IsSuccess, redosRes.Error?.Message);
        Assert.Empty(redosRes.Value![0].Matches);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Glob search took too long: {sw.Elapsed}");

        var normalRes = await engine.SearchAsync(
            _fixture.WorkspaceDir,
            [new CodeSearchQuery("glob", "**/*.cs")],
            CancellationToken.None);
        Assert.True(normalRes.IsSuccess, normalRes.Error?.Message);
        Assert.Contains("src/App.cs", normalRes.Value![0].Matches);
    }

    [Fact]
    public async Task CodeSearchEngine_ManagedFallback_CapsGiantSingleFileLineAndBytes()
    {
        var srcDir = Path.Combine(_fixture.WorkspaceDir, "src");
        Directory.CreateDirectory(srcDir);

        var giantLinePath = Path.Combine(srcDir, "GiantLine.txt");
        await File.WriteAllTextAsync(giantLinePath, "NEEDLE_START_" + new string('A', 80_000), new UTF8Encoding(false));

        var giantMultiLinePath = Path.Combine(srcDir, "GiantMultiLine.txt");
        var sb = new StringBuilder();
        sb.AppendLine("FIRST_LINE_NEEDLE");
        for (var i = 0; i < 1200; i++)
        {
            sb.AppendLine($"filler_line_{i:0000}_0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
        }
        sb.AppendLine("PAST_CAP_SENTINEL_999");
        await File.WriteAllTextAsync(giantMultiLinePath, sb.ToString(), new UTF8Encoding(false));

        var paths = new HaspraPathProvider(_fixture.DataDir);
        var opts = Options.Create(new HaspraOptions
        {
            RunChecks = new RunChecksOptions { MaxCapturedOutputBytes = 64 * 1024 }
        });
        var engine = new CodeSearchEngine(
            new WorkspacePathGuard(paths),
            new NestedGitIgnoreMatcher(),
            NullLogger<CodeSearchEngine>.Instance,
            opts);

        // Single-file path routes directly to ExecuteManagedFallbackSearch
        var lineRes = await engine.SearchAsync(
            _fixture.WorkspaceDir,
            [new CodeSearchQuery("text", "NEEDLE_START_", Path: "src/GiantLine.txt")],
            CancellationToken.None);
        Assert.True(lineRes.IsSuccess, lineRes.Error?.Message);
        var singleMatch = Assert.Single(lineRes.Value![0].Matches);
        Assert.StartsWith("src/GiantLine.txt:1:NEEDLE_START_", singleMatch, StringComparison.Ordinal);
        Assert.True(
            singleMatch.Length <= "src/GiantLine.txt:1:".Length + 32_768,
            $"Giant single line was not capped at 32,768 chars (actual length: {singleMatch.Length}).");

        // Multi-line file stops reading once MaxRipgrepCaptureBytes (64 KiB) is reached
        var multiRes = await engine.SearchAsync(
            _fixture.WorkspaceDir,
            [
                new CodeSearchQuery("text", "FIRST_LINE_NEEDLE", Path: "src/GiantMultiLine.txt"),
                new CodeSearchQuery("text", "PAST_CAP_SENTINEL_999", Path: "src/GiantMultiLine.txt")
            ],
            CancellationToken.None);
        Assert.True(multiRes.IsSuccess, multiRes.Error?.Message);
        Assert.Single(multiRes.Value![0].Matches);
        Assert.Empty(multiRes.Value[1].Matches);
    }

    [Fact]
    public async Task NestedGitIgnoreMatcher_PathologicalPattern_FailsClosedWithoutHang()
    {
        await File.WriteAllTextAsync(
            Path.Combine(_fixture.WorkspaceDir, ".gitignore"),
            "*a*a*a*a*a*a*a*a*a*b\n*.log\n",
            new UTF8Encoding(false));

        var matcher = new NestedGitIgnoreMatcher();
        var pathologicalPath = new string('a', 60) + "c.txt";

        var sw = Stopwatch.StartNew();
        var ignored = matcher.IsIgnored(_fixture.WorkspaceDir, pathologicalPath, isDirectory: false);
        sw.Stop();

        Assert.False(ignored);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"NestedGitIgnoreMatcher took too long: {sw.Elapsed}");
        Assert.True(matcher.IsIgnored(_fixture.WorkspaceDir, "debug.log", isDirectory: false));
        Assert.False(matcher.IsIgnored(_fixture.WorkspaceDir, "src/App.cs", isDirectory: false));
    }

    [Fact]
    public async Task CodeSearchEngine_ManagedFallback_RegexTimeout_StopsEntireParallelScan()
    {
        var srcDir = Path.Combine(_fixture.WorkspaceDir, "src");
        Directory.CreateDirectory(srcDir);

        var pathologicalLine = new string('a', 36) + "!";
        for (var i = 0; i < 30; i++)
        {
            await File.WriteAllTextAsync(
                Path.Combine(srcDir, $"file_{i:00}.txt"),
                pathologicalLine + "\n" + pathologicalLine + "\n",
                new UTF8Encoding(false));
        }

        var paths = new HaspraPathProvider(_fixture.DataDir);
        var engine = new CodeSearchEngine(
            new WorkspacePathGuard(paths),
            new NestedGitIgnoreMatcher(),
            NullLogger<CodeSearchEngine>.Instance)
        {
            FallbackRegexTimeout = TimeSpan.FromMilliseconds(100)
        };

        var sw = Stopwatch.StartNew();
        var matches = engine.ExecuteManagedFallbackSearch(
            _fixture.WorkspaceDir,
            _fixture.WorkspaceDir,
            new CodeSearchQuery("regex", "(a+)+$"),
            CancellationToken.None);
        sw.Stop();

        Assert.Empty(matches);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Managed fallback regex scan took too long: {sw.Elapsed}");
    }

    [Fact]
    public async Task OutlineExtractor_ExtractsCSharpAndMultiLanguageSymbols_WithoutStatementFalsePositives()
    {
        var csPath = Path.Combine(_fixture.WorkspaceDir, "RichSample.cs");
        await File.WriteAllTextAsync(csPath, """
            namespace Demo;

            public interface IWorker
            {
                Task<Result<OutlineFileDto>> ExtractOutlineAsync(string path);
            }

            public record ItemDto(int Id);
            public struct Point { public int X; }
            public enum Mode { Fast, Safe }

            public sealed partial class WorkerService : IWorker
            {
                private static partial Regex PatternRegex();

                public async Task<string> RunAsync(int id)
                {
                    if (Check(id))
                        return Foo(id);
                    else Fallback(id);
                    await Bar(id);
                    throw BuildError(id);
                    yield Helper(id);
                    new InnerWorker(id);
                    switch (id)
                    {
                        case MatchItem(1):
                            break;
                    }
                    return "ok";
                }

                public Dictionary<string, List<int>> GetMap(string key)
                {
                    return new Dictionary<string, List<int>>();
                }
            }
            """, new UTF8Encoding(false));

        var tsPath = Path.Combine(_fixture.WorkspaceDir, "sample.ts");
        await File.WriteAllTextAsync(tsPath, """
            export interface User { id: string; }
            export class Client {
                run() {}
            }
            export async function fetchAll() { return []; }
            export const compute = async (x: number) => x + 1;
            """, new UTF8Encoding(false));

        var pyPath = Path.Combine(_fixture.WorkspaceDir, "sample.py");
        await File.WriteAllTextAsync(pyPath, """
            class Processor:
                def run(self):
                    return 1

                async def fetch(self):
                    return 2
            """, new UTF8Encoding(false));

        var sqlPath = Path.Combine(_fixture.WorkspaceDir, "schema.sql");
        await File.WriteAllTextAsync(sqlPath, """
            CREATE TABLE IF NOT EXISTS users (
                id INTEGER PRIMARY KEY
            );
            CREATE OR REPLACE VIEW active_users AS SELECT id FROM users;
            """, new UTF8Encoding(false));

        var yamlPath = Path.Combine(_fixture.WorkspaceDir, "config.yaml");
        await File.WriteAllTextAsync(yamlPath, "service: haspra\nversion: 1.0.3\n", new UTF8Encoding(false));

        var htmlPath = Path.Combine(_fixture.WorkspaceDir, "page.svelte");
        await File.WriteAllTextAsync(htmlPath, "<script>\nconst x = 1;\n</script>\n<section>\n<p>hi</p>\n</section>\n", new UTF8Encoding(false));

        var extractor = new OutlineExtractor();

        var csRes = await extractor.ExtractOutlineAsync(_fixture.WorkspaceDir, "RichSample.cs", csPath);
        Assert.True(csRes.IsSuccess, csRes.Error?.Message);
        var csSyms = csRes.Value!.Symbols;
        Assert.Contains(csSyms, s => s.Name == "IWorker" && s.Kind == "interface");
        Assert.Contains(csSyms, s => s.Name == "ItemDto" && s.Kind == "record");
        Assert.Contains(csSyms, s => s.Name == "Point" && s.Kind == "struct");
        Assert.Contains(csSyms, s => s.Name == "Mode" && s.Kind == "enum");
        Assert.Contains(csSyms, s => s.Name == "WorkerService" && s.Kind == "class");
        Assert.Contains(csSyms, s => s.Name == "ExtractOutlineAsync" && s.Kind == "method");
        Assert.Contains(csSyms, s => s.Name == "PatternRegex" && s.Kind == "method");
        Assert.Contains(csSyms, s => s.Name == "RunAsync" && s.Kind == "method");
        Assert.Contains(csSyms, s => s.Name == "GetMap" && s.Kind == "method");

        foreach (var falsePositive in new[] { "Foo", "Bar", "BuildError", "Helper", "InnerWorker", "Check", "Fallback", "MatchItem", "if" })
        {
            Assert.DoesNotContain(csSyms, s => s.Name == falsePositive);
        }

        var tsRes = await extractor.ExtractOutlineAsync(_fixture.WorkspaceDir, "sample.ts", tsPath);
        Assert.True(tsRes.IsSuccess);
        Assert.Contains(tsRes.Value!.Symbols, s => s.Name == "User" && s.Kind == "interface");
        Assert.Contains(tsRes.Value.Symbols, s => s.Name == "Client" && s.Kind == "class");
        Assert.Contains(tsRes.Value.Symbols, s => s.Name == "fetchAll" && s.Kind == "function");
        Assert.Contains(tsRes.Value.Symbols, s => s.Name == "compute" && s.Kind == "function");

        var pyRes = await extractor.ExtractOutlineAsync(_fixture.WorkspaceDir, "sample.py", pyPath);
        Assert.True(pyRes.IsSuccess);
        Assert.Contains(pyRes.Value!.Symbols, s => s.Name == "Processor" && s.Kind == "class");
        Assert.Contains(pyRes.Value.Symbols, s => s.Name == "run" && s.Kind == "def");
        Assert.Contains(pyRes.Value.Symbols, s => s.Name == "fetch" && s.Kind == "def");

        var sqlRes = await extractor.ExtractOutlineAsync(_fixture.WorkspaceDir, "schema.sql", sqlPath);
        Assert.True(sqlRes.IsSuccess);
        Assert.Contains(sqlRes.Value!.Symbols, s => s.Name == "users" && s.Kind == "table");
        Assert.Contains(sqlRes.Value.Symbols, s => s.Name == "active_users" && s.Kind == "view");

        var yamlRes = await extractor.ExtractOutlineAsync(_fixture.WorkspaceDir, "config.yaml", yamlPath);
        Assert.True(yamlRes.IsSuccess);
        Assert.Contains(yamlRes.Value!.Symbols, s => s.Name == "service" && s.Kind == "key");
        Assert.Contains(yamlRes.Value.Symbols, s => s.Name == "version" && s.Kind == "key");

        var htmlRes = await extractor.ExtractOutlineAsync(_fixture.WorkspaceDir, "page.svelte", htmlPath);
        Assert.True(htmlRes.IsSuccess);
        Assert.Contains(htmlRes.Value!.Symbols, s => s.Name == "<script>" && s.Kind == "block");
        Assert.Contains(htmlRes.Value.Symbols, s => s.Name == "<section>" && s.Kind == "block");
    }

    [Fact]
    public async Task OutlineExtractor_AdversarialReDoSLines_CompletesFastAndExtractsValidSymbols()
    {
        var csPath = Path.Combine(_fixture.WorkspaceDir, "Adversarial.cs");
        var sb = new StringBuilder();
        // > 4096-char lines exercising MaxRegexLineChars guard
        sb.Append(new string(' ', 20_000)).AppendLine("not_a_symbol");
        sb.Append("public ").Append(new string(' ', 20_000)).AppendLine("still_not_a_symbol");
        sb.Append(string.Concat(Enumerable.Repeat("public ", 650))).AppendLine("string NoParenLong");
        // <= 4096-char adversarial lines exercising compiled atomic regexes directly
        sb.Append(new string(' ', 3_500)).Append("public   ").Append(new string(' ', 400)).AppendLine("NoParenShort");
        sb.Append(string.Concat(Enumerable.Repeat("public ", 300))).AppendLine("string RepeatedModsNoParen");
        sb.AppendLine("public sealed class ValidAfterReDoS");
        sb.AppendLine("{");
        sb.AppendLine("    public int Compute(int x) { return x + 1; }");
        sb.AppendLine("}");
        await File.WriteAllTextAsync(csPath, sb.ToString(), new UTF8Encoding(false));

        var extractor = new OutlineExtractor();
        var sw = Stopwatch.StartNew();
        var res = await extractor.ExtractOutlineAsync(_fixture.WorkspaceDir, "Adversarial.cs", csPath);
        sw.Stop();

        Assert.True(res.IsSuccess, res.Error?.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(1000), $"OutlineExtractor took too long: {sw.Elapsed}");
        Assert.Contains(res.Value!.Symbols, s => s.Name == "ValidAfterReDoS" && s.Kind == "class");
        Assert.Contains(res.Value.Symbols, s => s.Name == "Compute" && s.Kind == "method");
    }

    [Fact]
    public async Task OutlineExtractor_BoundedRead_StopsAtConfiguredMaxFileBytes_AndCapsLongLines()
    {
        var csPath = Path.Combine(_fixture.WorkspaceDir, "Bounded.cs");
        var sb = new StringBuilder();
        sb.AppendLine("public sealed class PrefixClass");
        sb.AppendLine("{");
        sb.AppendLine("    public void PrefixMethod() {}");
        sb.AppendLine("}");
        for (var i = 0; i < 60; i++)
        {
            sb.AppendLine($"// padding line {i:00} 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
        }
        sb.AppendLine("public sealed class TailPastCapClass");
        sb.AppendLine("{");
        sb.AppendLine("    public void TailPastCapMethod() {}");
        sb.AppendLine("}");
        await File.WriteAllTextAsync(csPath, sb.ToString(), new UTF8Encoding(false));

        var opts = Options.Create(new HaspraOptions
        {
            SpillCache = new SpillCacheOptions { MaxFileBytes = 2048 }
        });
        var extractor = new OutlineExtractor(opts);
        var res = await extractor.ExtractOutlineAsync(_fixture.WorkspaceDir, "Bounded.cs", csPath);

        Assert.True(res.IsSuccess, res.Error?.Message);
        Assert.Contains(res.Value!.Symbols, s => s.Name == "PrefixClass" && s.Kind == "class");
        Assert.Contains(res.Value.Symbols, s => s.Name == "PrefixMethod" && s.Kind == "method");
        Assert.DoesNotContain(res.Value.Symbols, s => s.Name == "TailPastCapClass");
        Assert.DoesNotContain(res.Value.Symbols, s => s.Name == "TailPastCapMethod");

        // Giant single line is capped at MaxOutlineLineChars (32,768)
        var giantPath = Path.Combine(_fixture.WorkspaceDir, "GiantLine.cs");
        await File.WriteAllTextAsync(giantPath, new string('Z', 50_000), new UTF8Encoding(false));
        var boundedLines = await OutlineExtractor.ReadBoundedLinesAsync(giantPath, 65_536, CancellationToken.None);
        var single = Assert.Single(boundedLines);
        Assert.Equal(OutlineExtractor.MaxOutlineLineChars, single.Length);
    }

    [Fact]
    public async Task ReadSlicesHandler_LineEndingRangeFidelity_AndSurrogatePairAcrossChunkBoundary()
    {
        var crlfPath = Path.Combine(_fixture.WorkspaceDir, "crlf.txt");
        var lfPath = Path.Combine(_fixture.WorkspaceDir, "lf.txt");
        var emptyPath = Path.Combine(_fixture.WorkspaceDir, "empty.txt");
        var emojiBoundaryPath = Path.Combine(_fixture.WorkspaceDir, "emoji-boundary.txt");
        var crlfBoundaryPath = Path.Combine(_fixture.WorkspaceDir, "crlf-boundary.txt");

        await File.WriteAllTextAsync(crlfPath, "line1\r\nline2\r\nline3\r\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(lfPath, "alpha\nbeta\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(emptyPath, string.Empty, new UTF8Encoding(false));

        // 4095 ASCII chars + 2 UTF-16 code units ('🚀') puts high surrogate at index 4095 and low surrogate at index 0 of chunk 2
        var emojiLine1 = new string('A', 4095) + "🚀TAIL";
        await File.WriteAllTextAsync(emojiBoundaryPath, emojiLine1 + "\nline2\n", new UTF8Encoding(false));

        // 4095 ASCII chars + "\r\n" puts '\r' at index 4095 of chunk 1 and '\n' at index 0 of chunk 2
        var crlfBoundaryLine1 = new string('B', 4095);
        await File.WriteAllTextAsync(crlfBoundaryPath, crlfBoundaryLine1 + "\r\nsecond\r\n", new UTF8Encoding(false));

        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();
        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var crlfAll = await mediator.SendAsync(new ReadSlicesQuery("demo", [new FileSliceRequest("crlf.txt", 1, 3)]));
        Assert.True(crlfAll.IsSuccess, crlfAll.Error?.Message);
        Assert.False(crlfAll.Value!.Truncated);
        var crlfChunk = Assert.Single(crlfAll.Value.Chunks);
        Assert.Equal("line1\nline2\nline3", crlfChunk.Content);
        Assert.Equal(1, crlfChunk.StartLine);
        Assert.Equal(3, crlfChunk.EndLine);
        Assert.Equal(3, crlfChunk.TotalLines);

        var crlfMid = await mediator.SendAsync(new ReadSlicesQuery("demo", [new FileSliceRequest("crlf.txt", 2, 2)]));
        Assert.True(crlfMid.IsSuccess);
        Assert.Equal("line2", crlfMid.Value!.Chunks[0].Content);
        Assert.Equal(2, crlfMid.Value.Chunks[0].StartLine);
        Assert.Equal(2, crlfMid.Value.Chunks[0].EndLine);
        Assert.Equal(3, crlfMid.Value.Chunks[0].TotalLines);

        var lfRes = await mediator.SendAsync(new ReadSlicesQuery("demo", [new FileSliceRequest("lf.txt", 1, 5)]));
        Assert.True(lfRes.IsSuccess);
        Assert.Equal("alpha\nbeta", lfRes.Value!.Chunks[0].Content);
        Assert.Equal(1, lfRes.Value.Chunks[0].StartLine);
        Assert.Equal(2, lfRes.Value.Chunks[0].EndLine);
        Assert.Equal(2, lfRes.Value.Chunks[0].TotalLines);

        var emptyRes = await mediator.SendAsync(new ReadSlicesQuery("demo", [new FileSliceRequest("empty.txt", 1, 5)]));
        Assert.True(emptyRes.IsSuccess);
        Assert.Equal(string.Empty, emptyRes.Value!.Chunks[0].Content);
        Assert.Equal(1, emptyRes.Value.Chunks[0].StartLine);
        Assert.Equal(1, emptyRes.Value.Chunks[0].EndLine);
        Assert.Equal(0, emptyRes.Value.Chunks[0].TotalLines);

        var multiRes = await mediator.SendAsync(new ReadSlicesQuery("demo",
        [
            new FileSliceRequest("crlf.txt", 1, 2),
            new FileSliceRequest("lf.txt", 2, 2)
        ]));
        Assert.True(multiRes.IsSuccess);
        Assert.False(multiRes.Value!.Truncated);
        Assert.Equal(2, multiRes.Value.Chunks.Count);
        Assert.Equal("line1\nline2", multiRes.Value.Chunks[0].Content);
        Assert.Equal("beta", multiRes.Value.Chunks[1].Content);

        var emojiRes = await mediator.SendAsync(new ReadSlicesQuery("demo", [new FileSliceRequest("emoji-boundary.txt", 1, 2)]));
        Assert.True(emojiRes.IsSuccess, emojiRes.Error?.Message);
        Assert.False(emojiRes.Value!.Truncated);
        Assert.Equal(emojiLine1 + "\nline2", emojiRes.Value.Chunks[0].Content);
        Assert.Equal(2, emojiRes.Value.Chunks[0].TotalLines);

        var crlfBoundaryRes = await mediator.SendAsync(new ReadSlicesQuery("demo", [new FileSliceRequest("crlf-boundary.txt", 1, 2)]));
        Assert.True(crlfBoundaryRes.IsSuccess, crlfBoundaryRes.Error?.Message);
        Assert.False(crlfBoundaryRes.Value!.Truncated);
        Assert.Equal(crlfBoundaryLine1 + "\nsecond", crlfBoundaryRes.Value.Chunks[0].Content);
        Assert.Equal(2, crlfBoundaryRes.Value.Chunks[0].TotalLines);
    }

    [Fact]
    public async Task ReadSlicesHandler_SingleLineMinifiedFile_StopsAtMaxFileBytesAndSpillsSafely()
    {
        var minifiedPath = Path.Combine(_fixture.WorkspaceDir, "minified.js");
        await File.WriteAllTextAsync(minifiedPath, new string('x', 256 * 1024), new UTF8Encoding(false));

        // Also test a file where a 4-byte emoji lands right across the MaxFileBytes boundary
        var emojiCapPath = Path.Combine(_fixture.WorkspaceDir, "emoji-cap.txt");
        await File.WriteAllTextAsync(emojiCapPath, new string('a', 2046) + "🚀" + new string('z', 10_000), new UTF8Encoding(false));

        using var sp = _fixture.BuildServices(o =>
        {
            o.SpillCache.MaxInlineBytes = 512;
            o.SpillCache.MaxFileBytes = 2048;
        });
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();
        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var pathProvider = sp.GetRequiredService<IHaspraPathProvider>();

        var res = await mediator.SendAsync(new ReadSlicesQuery("demo", [new FileSliceRequest("minified.js", 1, 10)]));
        Assert.True(res.IsSuccess, res.Error?.Message);
        Assert.True(res.Value!.Truncated);
        Assert.False(string.IsNullOrWhiteSpace(res.Value.SpillId));
        Assert.True(Encoding.UTF8.GetByteCount(res.Value.Chunks[0].Content) <= 512);

        var spillFilePath = Path.Combine(pathProvider.SpillsDirectory, $"{res.Value.SpillId}.txt");
        Assert.True(File.Exists(spillFilePath));
        Assert.True(new FileInfo(spillFilePath).Length <= 2048);

        var emojiCapRes = await mediator.SendAsync(new ReadSlicesQuery("demo", [new FileSliceRequest("emoji-cap.txt", 1, 5)]));
        Assert.True(emojiCapRes.IsSuccess, emojiCapRes.Error?.Message);
        Assert.True(emojiCapRes.Value!.Truncated);
        Assert.False(string.IsNullOrWhiteSpace(emojiCapRes.Value.SpillId));
        var emojiSpillPath = Path.Combine(pathProvider.SpillsDirectory, $"{emojiCapRes.Value.SpillId}.txt");
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var rawSpillBytes = await File.ReadAllBytesAsync(emojiSpillPath);
        Assert.True(rawSpillBytes.Length <= 2048);
        var decodedSpill = strictUtf8.GetString(rawSpillBytes);
        Assert.DoesNotContain('\uFFFD', decodedSpill);
    }

    [Fact]
    public async Task ReadSlicesHandler_CumulativeMultiSliceCap_EnforcesGate2AndFileChecksAfterBudgetExhaustion()
    {
        await File.WriteAllTextAsync(Path.Combine(_fixture.WorkspaceDir, "big1.txt"), new string('M', 64 * 1024), new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(_fixture.WorkspaceDir, ".env"), "API_KEY=SUPER_SECRET\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(_fixture.WorkspaceDir, "f1.txt"), new string('1', 1200) + "\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(_fixture.WorkspaceDir, "f2.txt"), new string('2', 1200) + "\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(_fixture.WorkspaceDir, "f3.txt"), new string('3', 1200) + "\n", new UTF8Encoding(false));

        using var sp = _fixture.BuildServices(o =>
        {
            o.SpillCache.MaxInlineBytes = 512;
            o.SpillCache.MaxFileBytes = 2048;
        });
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();
        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var pathProvider = sp.GetRequiredService<IHaspraPathProvider>();

        // 1. Slice #1 exhausts MaxFileBytes, slice #2 targets Hard Secret Denylist (.env) -> MUST fail closed at Gate 2
        var secretRes = await mediator.SendAsync(new ReadSlicesQuery("demo",
        [
            new FileSliceRequest("big1.txt", 1, 10),
            new FileSliceRequest(".env", 1, 5)
        ]));
        Assert.True(secretRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.SecretDenied, secretRes.Error!.ErrorCode);
        Assert.Equal(2, secretRes.Error.Gate);

        // 2. Slice #1 exhausts MaxFileBytes, slice #2 targets missing file -> MUST fail with FileNotFound
        var missingRes = await mediator.SendAsync(new ReadSlicesQuery("demo",
        [
            new FileSliceRequest("big1.txt", 1, 10),
            new FileSliceRequest("does-not-exist.txt", 1, 5)
        ]));
        Assert.True(missingRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.FileNotFound, missingRes.Error!.ErrorCode);

        // 3. 3 valid files exceeding cumulative MaxFileBytes (3600 > 2048) -> bounded spill cleanly returned
        var multiRes = await mediator.SendAsync(new ReadSlicesQuery("demo",
        [
            new FileSliceRequest("f1.txt", 1, 10),
            new FileSliceRequest("f2.txt", 1, 10),
            new FileSliceRequest("f3.txt", 1, 10)
        ]));
        Assert.True(multiRes.IsSuccess, multiRes.Error?.Message);
        Assert.True(multiRes.Value!.Truncated);
        Assert.False(string.IsNullOrWhiteSpace(multiRes.Value.SpillId));
        Assert.True(Encoding.UTF8.GetByteCount(multiRes.Value.Chunks[0].Content) <= 512);
        var spillFilePath = Path.Combine(pathProvider.SpillsDirectory, $"{multiRes.Value.SpillId}.txt");
        Assert.True(File.Exists(spillFilePath));
        Assert.True(new FileInfo(spillFilePath).Length <= 2048);
    }

    private static void RunGit(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        proc.WaitForExit(10000);
        Assert.Equal(0, proc.ExitCode);
    }

    public void Dispose() => _fixture.Dispose();
}
