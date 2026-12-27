using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Execution;
using Haspra.Host;
using Haspra.Host.Cli;
using Haspra.Host.Cli.ClientExporters;
using Haspra.Host.Services;
using Haspra.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Haspra.Tests;

public sealed class DoctorClientsSyncAndStdioTests : IDisposable
{
    private readonly string _tempRoot;

    public DoctorClientsSyncAndStdioTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"haspra-pr3-tests-{Guid.NewGuid():N}");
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
            // Ignore temp file handle locks on Windows
        }
    }

    [Fact]
    public async Task DoctorCommand_HealthyBuiltInConfig_ReturnsExit0_AndJsonOutput()
    {
        var dataDir = Path.Combine(_tempRoot, "doctor-ok-data");
        var cacheDir = Path.Combine(_tempRoot, "doctor-ok-cache");
        var wsDir = Path.Combine(_tempRoot, "doctor-ok-ws");
        var fakeHome = Path.Combine(_tempRoot, "doctor-ok-home");
        Directory.CreateDirectory(wsDir);
        Directory.CreateDirectory(fakeHome);

        var paths = new HaspraPathProvider(dataDir, cacheDir);
        var pathGuard = new WorkspacePathGuard(paths);
        var optsValue = new HaspraOptions
        {
            SdlcBundlePath = null,
            UseBuiltInSdlcPack = true,
            Workspaces = [new WorkspaceSeedOptions { Alias = "demo", RootPath = wsDir }]
        };
        var opts = Options.Create(optsValue);

        await CliCommandHandler.EnsureDefaultConfigFileAsync(paths);
        var protector = OperatingSystem.IsWindows()
            ? (ISecretProtector)new WindowsDpapiSecretProtector()
            : new UnixFileModeSecretProtector();
        var authSvc = new BearerTokenAuthService(paths, protector, opts, NullLogger<BearerTokenAuthService>.Instance);
        await authSvc.EnsureInitializedAsync();

        var dbOptions = new DbContextOptionsBuilder<HaspraDbContext>()
            .UseSqlite($"Data Source={paths.DatabaseFilePath};Mode=ReadWriteCreate;Pooling=False")
            .Options;
        IDbContextFactory<HaspraDbContext> dbFactory = new SimpleDbContextFactory(dbOptions);
        var initializer = new DbFirstSchemaInitializer(dbFactory, paths, pathGuard, opts, NullLogger<DbFirstSchemaInitializer>.Instance);
        await initializer.InitializeAsync();

        var gitStub = new StubGitContextService(isGitRepo: true, branch: "feat/healthy", isProtected: false);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await DoctorCommand.ExecuteAsync(
            ["doctor", "--json"],
            paths,
            pathGuard,
            opts,
            gitContextService: gitStub,
            dbContextFactory: dbFactory,
            embeddedSdlcPack: new EmbeddedSdlcPackProvider(),
            stdout: stdout,
            stderr: stderr,
            ct: CancellationToken.None,
            portListeningProbe: (_, _) => Task.FromResult(true),
            ripgrepAvailableProbe: () => true,
            homeDirOverride: fakeHome,
            projectDirOverride: wsDir);

        Assert.Equal(0, exit);
        Assert.Equal(string.Empty, stderr.ToString());

        using var doc = JsonDocument.Parse(stdout.ToString());
        Assert.Equal("OK", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(0, doc.RootElement.GetProperty("exitCode").GetInt32());

        var checks = doc.RootElement.GetProperty("checks").EnumerateArray().ToList();
        Assert.Contains(checks, c => c.GetProperty("id").GetString() == "sdlc.pack" && c.GetProperty("status").GetString() == "OK");
        Assert.Contains(checks, c => c.GetProperty("id").GetString() == "storage.sqlite" && c.GetProperty("status").GetString() == "OK");
        Assert.Contains(checks, c => c.GetProperty("id").GetString() == "workspace.demo" && c.GetProperty("status").GetString() == "OK");
    }

    [Fact]
    public async Task DoctorCommand_Option1ALegacySilentSkipAndProtectedBranch_ReturnsExit2Warning_AndMissingBundleReturnsExit1()
    {
        var dataDir = Path.Combine(_tempRoot, "doctor-warn-data");
        var cacheDir = Path.Combine(_tempRoot, "doctor-warn-cache");
        var wsDir = Path.Combine(_tempRoot, "doctor-warn-ws");
        var fakeHome = Path.Combine(_tempRoot, "doctor-warn-home");
        Directory.CreateDirectory(wsDir);
        Directory.CreateDirectory(fakeHome);

        var paths = new HaspraPathProvider(dataDir, cacheDir);
        var pathGuard = new WorkspacePathGuard(paths);

        // Option 1A legacy config: UseBuiltInSdlcPack == null, SdlcBundlePath == null
        var legacyOpts = Options.Create(new HaspraOptions
        {
            SdlcBundlePath = null,
            UseBuiltInSdlcPack = null,
            Workspaces = [new WorkspaceSeedOptions { Alias = "main-ws", RootPath = wsDir }]
        });
        await CliCommandHandler.EnsureDefaultConfigFileAsync(paths);

        var protector = OperatingSystem.IsWindows()
            ? (ISecretProtector)new WindowsDpapiSecretProtector()
            : new UnixFileModeSecretProtector();
        var authSvc = new BearerTokenAuthService(paths, protector, legacyOpts, NullLogger<BearerTokenAuthService>.Instance);
        await authSvc.EnsureInitializedAsync();

        var dbOptions = new DbContextOptionsBuilder<HaspraDbContext>()
            .UseSqlite($"Data Source={paths.DatabaseFilePath};Mode=ReadWriteCreate;Pooling=False")
            .Options;
        IDbContextFactory<HaspraDbContext> dbFactory = new SimpleDbContextFactory(dbOptions);
        var initializer = new DbFirstSchemaInitializer(dbFactory, paths, pathGuard, legacyOpts, NullLogger<DbFirstSchemaInitializer>.Instance);
        await initializer.InitializeAsync();

        var gitProtected = new StubGitContextService(isGitRepo: true, branch: "main", isProtected: true);

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await DoctorCommand.ExecuteAsync(
                ["doctor"],
                paths,
                pathGuard,
                legacyOpts,
                gitContextService: gitProtected,
                dbContextFactory: dbFactory,
                stdout: stdout,
                stderr: stderr,
                ct: CancellationToken.None,
                portListeningProbe: (_, _) => Task.FromResult(true),
                ripgrepAvailableProbe: () => true,
                homeDirOverride: fakeHome,
                projectDirOverride: wsDir);

            Assert.Equal(2, exit);
            var text = stdout.ToString();
            Assert.Contains("Built-in SDLC Pack is available in v1.1.0", text, StringComparison.Ordinal);
            Assert.Contains("protected branch 'main'", text, StringComparison.Ordinal);
        }

        // Missing custom SdlcBundlePath -> Exit 1 ERROR
        var brokenOpts = Options.Create(new HaspraOptions
        {
            SdlcBundlePath = Path.Combine(_tempRoot, "nonexistent-bundle"),
            Workspaces = [new WorkspaceSeedOptions { Alias = "main-ws", RootPath = wsDir }]
        });

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await DoctorCommand.ExecuteAsync(
                ["doctor", "--json"],
                paths,
                pathGuard,
                brokenOpts,
                gitContextService: gitProtected,
                stdout: stdout,
                stderr: stderr,
                ct: CancellationToken.None,
                portListeningProbe: (_, _) => Task.FromResult(true),
                ripgrepAvailableProbe: () => true,
                homeDirOverride: fakeHome,
                projectDirOverride: wsDir);

            Assert.Equal(1, exit);
            using var doc = JsonDocument.Parse(stdout.ToString());
            Assert.Equal("ERROR", doc.RootElement.GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task ClientsSync_AllSevenTargets_DryRunSyncAndUnsync_EnforcesOwnershipAndDirectorNonCollision()
    {
        var fakeHome = Path.Combine(_tempRoot, "sync-home");
        var fakeProject = Path.Combine(_tempRoot, "sync-project");
        Directory.CreateDirectory(fakeHome);
        Directory.CreateDirectory(fakeProject);

        // Pre-seed director-agent files in ~/.gemini (MUST NEVER be touched even with --force!)
        var geminiRoot = Path.Combine(fakeHome, ".gemini");
        var directorAgentDir = Path.Combine(geminiRoot, "antigravity", "agents");
        var directorPluginDir = Path.Combine(geminiRoot, "config", "plugins", "antigravity-video-director");
        Directory.CreateDirectory(directorAgentDir);
        Directory.CreateDirectory(directorPluginDir);

        var directorAgentFile = Path.Combine(directorAgentDir, "video-director.md");
        var directorPluginFile = Path.Combine(directorPluginDir, "plugin.json");
        var directorAddonsFile = Path.Combine(geminiRoot, ".director-addons.json");
        var directorEnvFile = Path.Combine(geminiRoot, ".director-keys.env");
        await File.WriteAllTextAsync(directorAgentFile, "# Director Original\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(directorPluginFile, "{\"name\":\"antigravity-video-director\"}\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(directorAddonsFile, "{\"withBlender\":false}\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(directorEnvFile, "# director env\n", new UTF8Encoding(false));

        // Pre-seed shared mcp_config.json with existing servers (vaultra, context7)
        var mcpConfigPath = Path.Combine(geminiRoot, "antigravity", "mcp_config.json");
        await File.WriteAllTextAsync(
            mcpConfigPath,
            """{"mcpServers":{"vaultra":{"serverUrl":"http://127.0.0.1:8100/mcp"},"context7":{"serverUrl":"https://mcp.context7.com/mcp"}}}""",
            new UTF8Encoding(false));

        // Pre-seed user-owned file in Claude target
        var claudeAgentsDir = Path.Combine(fakeHome, ".claude", "agents");
        Directory.CreateDirectory(claudeAgentsDir);
        var userOwnedTeamLead = Path.Combine(claudeAgentsDir, "team-lead.md");
        await File.WriteAllTextAsync(userOwnedTeamLead, "# My Custom User-Owned Claude Team Lead\n", new UTF8Encoding(false));

        // 1. Verify Strict Non-Collision Guard directly
        Assert.True(ManagedSyncManifestStore.IsProtectedNonCollisionPath("antigravity", "antigravity/agents/video-director.md"));
        Assert.True(ManagedSyncManifestStore.IsProtectedNonCollisionPath("antigravity", "config/agents/scene-svelte-three.md"));
        Assert.True(ManagedSyncManifestStore.IsProtectedNonCollisionPath("antigravity", "config/plugins/antigravity-video-director/hooks.json"));
        Assert.True(ManagedSyncManifestStore.IsProtectedNonCollisionPath("antigravity", ".director-addons.json"));
        Assert.True(ManagedSyncManifestStore.IsProtectedNonCollisionPath("antigravity", ".director-keys.env"));
        Assert.False(ManagedSyncManifestStore.IsProtectedNonCollisionPath("antigravity", "antigravity/agents/team-lead.md"));

        // 2. --dry-run creates zero files in any new target
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await ClientsSyncCommand.ExecuteAsync(
                ["clients", "sync", "--targets", "all", "--dry-run", "--with-mcp-config"],
                stdout,
                stderr,
                CancellationToken.None,
                homeDirOverride: fakeHome,
                projectDirOverride: fakeProject,
                haspraExeOverride: "haspra");
            Assert.Equal(0, exit);
            Assert.Equal(string.Empty, stderr.ToString());
            Assert.Contains("[DRY-RUN]", stdout.ToString(), StringComparison.Ordinal);
        }

        Assert.False(Directory.Exists(Path.Combine(fakeHome, ".codex")));
        Assert.False(Directory.Exists(Path.Combine(fakeProject, ".cursor")));
        Assert.False(Directory.Exists(Path.Combine(fakeHome, ".config", "opencode")));
        Assert.False(Directory.Exists(Path.Combine(fakeProject, ".github")));
        Assert.False(Directory.Exists(Path.Combine(fakeProject, ".agents")));
        Assert.False(File.Exists(Path.Combine(geminiRoot, ManagedSyncManifestStore.ManifestFileName)));

        // 3. Real sync across all 7 targets + --with-mcp-config
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await ClientsSyncCommand.ExecuteAsync(
                ["clients", "sync", "--targets", "all", "--with-mcp-config"],
                stdout,
                stderr,
                CancellationToken.None,
                homeDirOverride: fakeHome,
                projectDirOverride: fakeProject,
                haspraExeOverride: "haspra");
            Assert.Equal(0, exit);
            Assert.Equal(string.Empty, stderr.ToString());
        }

        // Verify all 7 target outputs + hooks.json pointing to 'haspra guardrail-check' (zero Node.js)
        var hooksJsonPath = Path.Combine(geminiRoot, "config", "plugins", "haspra-sdlc", "hooks.json");
        Assert.True(File.Exists(hooksJsonPath));
        var hooksText = await File.ReadAllTextAsync(hooksJsonPath);
        Assert.Contains("haspra guardrail-check", hooksText, StringComparison.Ordinal);
        Assert.DoesNotContain("node ", hooksText, StringComparison.OrdinalIgnoreCase);

        Assert.True(File.Exists(Path.Combine(geminiRoot, "antigravity", "agents", "team-lead.md")));
        Assert.True(File.Exists(Path.Combine(fakeHome, ".claude", "agents", "code-explorer.md")));
        Assert.True(File.Exists(Path.Combine(fakeHome, ".codex", "AGENTS.md")));
        Assert.True(File.Exists(Path.Combine(fakeProject, ".cursor", "rules", "00-haspra-engineering-rules.mdc")));
        Assert.True(File.Exists(Path.Combine(fakeHome, ".config", "opencode", "agents", "team-lead.md")));
        Assert.True(File.Exists(Path.Combine(fakeProject, ".github", "copilot-instructions.md")));
        Assert.True(File.Exists(Path.Combine(fakeProject, ".github", "agents", "team-lead.agent.md")));
        Assert.True(File.Exists(Path.Combine(fakeProject, ".agents", "AGENTS.md")));
        Assert.True(File.Exists(Path.Combine(fakeProject, ".agents", "skills", "dotnet-cqrs-patterns", "SKILL.md")));

        // Verify user-owned Claude file was preserved (SKIP) without --force
        Assert.Equal("# My Custom User-Owned Claude Team Lead\n", await File.ReadAllTextAsync(userOwnedTeamLead));

        // Verify mcp_config.json safely merged haspra while keeping vaultra & context7 intact
        using (var mcpDoc = JsonDocument.Parse(await File.ReadAllTextAsync(mcpConfigPath)))
        {
            var servers = mcpDoc.RootElement.GetProperty("mcpServers");
            Assert.Equal("http://127.0.0.1:8100/mcp", servers.GetProperty("vaultra").GetProperty("serverUrl").GetString());
            Assert.Equal("https://mcp.context7.com/mcp", servers.GetProperty("context7").GetProperty("serverUrl").GetString());
            Assert.Equal("http://127.0.0.1:5100/mcp", servers.GetProperty("haspra").GetProperty("serverUrl").GetString());
        }

        // 4. Modify a managed file in OpenCode -> subsequent sync preserves it without --force, unsync preserves it
        var openCodeAgent = Path.Combine(fakeHome, ".config", "opencode", "agents", "team-lead.md");
        await File.WriteAllTextAsync(openCodeAgent, "# Manually Tweaked OpenCode Agent\n", new UTF8Encoding(false));

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await ClientsSyncCommand.ExecuteAsync(
                ["clients", "sync", "--targets", "opencode"],
                stdout,
                stderr,
                CancellationToken.None,
                homeDirOverride: fakeHome,
                projectDirOverride: fakeProject);
            Assert.Equal(0, exit);
            Assert.Contains("SKIP", stdout.ToString(), StringComparison.Ordinal);
        }
        Assert.Equal("# Manually Tweaked OpenCode Agent\n", await File.ReadAllTextAsync(openCodeAgent));

        // 5. Unsync all + --with-mcp-config -> removes managed files & only mcpServers.haspra, preserves user-modified & director-agent files
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await ClientsSyncCommand.ExecuteAsync(
                ["clients", "unsync", "--targets", "all", "--with-mcp-config"],
                stdout,
                stderr,
                CancellationToken.None,
                homeDirOverride: fakeHome,
                projectDirOverride: fakeProject);
            Assert.Equal(0, exit);
        }

        Assert.False(File.Exists(hooksJsonPath));
        Assert.False(File.Exists(Path.Combine(fakeHome, ".codex", "AGENTS.md")));
        Assert.False(File.Exists(Path.Combine(fakeHome, ".codex", ManagedSyncManifestStore.ManifestFileName)));
        Assert.True(File.Exists(openCodeAgent)); // user-modified preserved
        Assert.True(File.Exists(userOwnedTeamLead)); // user-owned preserved

        // Director-agent files remain 100% untouched
        Assert.Equal("# Director Original\n", await File.ReadAllTextAsync(directorAgentFile));
        Assert.Equal("{\"name\":\"antigravity-video-director\"}\n", await File.ReadAllTextAsync(directorPluginFile));
        Assert.Equal("{\"withBlender\":false}\n", await File.ReadAllTextAsync(directorAddonsFile));
        Assert.Equal("# director env\n", await File.ReadAllTextAsync(directorEnvFile));

        // mcp_config.json still has vaultra & context7, but haspra entry was cleanly removed
        using (var mcpDoc = JsonDocument.Parse(await File.ReadAllTextAsync(mcpConfigPath)))
        {
            var servers = mcpDoc.RootElement.GetProperty("mcpServers");
            Assert.True(servers.TryGetProperty("vaultra", out _));
            Assert.True(servers.TryGetProperty("context7", out _));
            Assert.False(servers.TryGetProperty("haspra", out _));
        }

        // 6. Verify --no-hooks omits hooks.json for antigravity
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await ClientsSyncCommand.ExecuteAsync(
                ["clients", "sync", "--targets", "antigravity", "--no-hooks"],
                stdout,
                stderr,
                CancellationToken.None,
                homeDirOverride: fakeHome,
                projectDirOverride: fakeProject);
            Assert.Equal(0, exit);
        }
        Assert.False(File.Exists(hooksJsonPath));
        Assert.True(File.Exists(Path.Combine(geminiRoot, "antigravity", "agents", "team-lead.md")));
    }

    [Fact]
    public async Task StdioHostRunner_InitializeAndToolsList_ReturnsPureJsonRpcWithEightAnnotatedTools()
    {
        Assert.True(StdioHostRunner.IsStdioInvocation(["--stdio"]));
        Assert.False(StdioHostRunner.IsStdioInvocation(["doctor"]));

        var dataDir = Path.Combine(_tempRoot, "stdio-data");
        var cacheDir = Path.Combine(_tempRoot, "stdio-cache");

        var clientToServer = new Pipe();
        var serverToClient = new Pipe();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var host = StdioHostRunner.BuildHost(
            ["--stdio"],
            overrideDataDir: dataDir,
            overrideCacheDir: cacheDir,
            inputStream: clientToServer.Reader.AsStream(),
            outputStream: serverToClient.Writer.AsStream());

        var initializer = host.Services.GetRequiredService<DbFirstSchemaInitializer>();
        await initializer.InitializeAsync(cts.Token);

        await host.StartAsync(cts.Token);
        try
        {
            await using var writer = new StreamWriter(clientToServer.Writer.AsStream(), new UTF8Encoding(false), leaveOpen: true)
            {
                AutoFlush = true
            };
            using var reader = new StreamReader(serverToClient.Reader.AsStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

            // 1. Send MCP initialize
            await writer.WriteLineAsync(
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"glama-smoke","version":"1.0"}}}""");

            var initLine = await reader.ReadLineAsync(cts.Token);
            Assert.NotNull(initLine);
            using (var initDoc = JsonDocument.Parse(initLine!))
            {
                Assert.Equal(1, initDoc.RootElement.GetProperty("id").GetInt32());
                var serverInfo = initDoc.RootElement.GetProperty("result").GetProperty("serverInfo");
                Assert.Equal("haspra", serverInfo.GetProperty("name").GetString());
            }

            // 2. Send notifications/initialized + tools/list
            await writer.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""");
            await writer.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");

            var toolsLine = await reader.ReadLineAsync(cts.Token);
            Assert.NotNull(toolsLine);
            using (var toolsDoc = JsonDocument.Parse(toolsLine!))
            {
                Assert.Equal(2, toolsDoc.RootElement.GetProperty("id").GetInt32());
                var tools = toolsDoc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
                Assert.Equal(8, tools.Count);

                var listWs = tools.Single(t => t.GetProperty("name").GetString() == "list_workspaces");
                Assert.True(listWs.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
                Assert.False(listWs.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
                Assert.True(listWs.TryGetProperty("outputSchema", out _));

                var applyEdits = tools.Single(t => t.GetProperty("name").GetString() == "apply_edits");
                Assert.False(applyEdits.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
                Assert.True(applyEdits.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
                Assert.True(applyEdits.TryGetProperty("outputSchema", out _));

                // Verify TDQS JSON Schema 2020-12 input constraints & outputSchema across all 8 tools
                foreach (var tool in tools)
                {
                    Assert.True(
                        tool.TryGetProperty("outputSchema", out var outSchema) && outSchema.ValueKind == JsonValueKind.Object,
                        $"Tool '{tool.GetProperty("name").GetString()}' must advertise typed outputSchema.");
                }

                var gitStatus = tools.Single(t => t.GetProperty("name").GetString() == "git_status_diff");
                var modeProp = gitStatus.GetProperty("inputSchema").GetProperty("properties").GetProperty("mode");
                var modeEnums = modeProp.GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
                Assert.Contains("status", modeEnums);
                Assert.Contains("diff_stat", modeEnums);

                var runChecks = tools.Single(t => t.GetProperty("name").GetString() == "run_checks");
                var timeoutProp = runChecks.GetProperty("inputSchema").GetProperty("properties").GetProperty("timeoutSeconds");
                Assert.Equal(1, timeoutProp.GetProperty("minimum").GetInt32());
                Assert.Equal(600, timeoutProp.GetProperty("maximum").GetInt32());

                var batchSearch = tools.Single(t => t.GetProperty("name").GetString() == "batch_search");
                var queriesProp = batchSearch.GetProperty("inputSchema").GetProperty("properties").GetProperty("queries");
                Assert.Equal(1, queriesProp.GetProperty("minItems").GetInt32());
                Assert.Equal(20, queriesProp.GetProperty("maxItems").GetInt32());
            }

            // 3. Call list_workspaces and verify dual TextContentBlock + StructuredContent
            await writer.WriteLineAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"list_workspaces","arguments":{}}}""");
            var callLine = await reader.ReadLineAsync(cts.Token);
            Assert.NotNull(callLine);
            using (var callDoc = JsonDocument.Parse(callLine!))
            {
                Assert.Equal(3, callDoc.RootElement.GetProperty("id").GetInt32());
                var callResult = callDoc.RootElement.GetProperty("result");
                Assert.False(callResult.TryGetProperty("isError", out var isErr) && isErr.GetBoolean());
                Assert.True(callResult.TryGetProperty("structuredContent", out var structured));
                Assert.True(structured.TryGetProperty("workspaces", out _));
                var textBlock = callResult.GetProperty("content")[0].GetProperty("text").GetString();
                Assert.Contains("workspaces", textBlock);
            }

            await clientToServer.Writer.CompleteAsync();
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }

    private sealed class SimpleDbContextFactory(DbContextOptions<HaspraDbContext> options) : IDbContextFactory<HaspraDbContext>
    {
        public HaspraDbContext CreateDbContext() => new(options);
    }

    private sealed class StubGitContextService(bool isGitRepo, string? branch, bool isProtected) : IGitContextService
    {
        public Task<GitBranchInfo> GetBranchInfoAsync(
            string workspaceRootPath,
            IReadOnlyList<string> protectedBranches,
            CancellationToken ct = default) =>
            Task.FromResult(new GitBranchInfo(isGitRepo, branch, isProtected));

        public Task<Result<GitReadOnlyResult>> ExecuteReadOnlyAsync(
            string workspaceRootPath,
            string mode,
            string? relativePath,
            IReadOnlyList<string> protectedBranches,
            CancellationToken ct = default) =>
            Task.FromResult(Result<GitReadOnlyResult>.Success(new GitReadOnlyResult(branch, isProtected, string.Empty)));
    }

    [Fact]
    public void EmbeddedSdlcPack_SupportsVaultraMcpAndHasproSdlcPluginPaths()
    {
        var pack = new EmbeddedSdlcPackProvider();
        Assert.True(pack.TryGetArtifact("agent", "team-lead", out _, out var teamLead));
        Assert.True(pack.TryGetArtifact("rule", "TEAM_LEAD_OPTIONAL_GATES", out _, out var optionalGates));
        Assert.True(pack.TryGetArtifact("agent", "qa-auditor", out _, out var qaAuditor));

        Assert.Contains("vaultra", teamLead, StringComparison.Ordinal);
        Assert.Contains("haspra-sdlc", teamLead, StringComparison.Ordinal);
        Assert.Contains("vaultra", optionalGates, StringComparison.Ordinal);
        Assert.Contains("topic_key", optionalGates, StringComparison.Ordinal);
        Assert.Contains("haspra-sdlc", qaAuditor, StringComparison.Ordinal);
    }
}

[Collection("HostEnvTests")]
public sealed class HostEntryPointCliStdoutTests : IDisposable
{
    private readonly string _tempRoot;

    public HostEntryPointCliStdoutTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"haspra-cli-stdout-{Guid.NewGuid():N}");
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
            // Ignore temp file handle locks on Windows
        }
    }

    [Fact]
    public async Task RunAsync_DoctorJson_WithSeededDatabase_WritesPureJsonWithoutEfCoreLogsToStdout()
    {
        var dataDir = Path.Combine(_tempRoot, "data");
        var wsDir = Path.Combine(_tempRoot, "ws");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(wsDir);

        var paths = new HaspraPathProvider(dataDir);
        var pathGuard = new WorkspacePathGuard(paths);
        var optsValue = new HaspraOptions
        {
            SdlcBundlePath = null,
            UseBuiltInSdlcPack = true,
            Workspaces = [new WorkspaceSeedOptions { Alias = "demo", RootPath = wsDir }]
        };
        var opts = Options.Create(optsValue);

        await CliCommandHandler.EnsureDefaultConfigFileAsync(paths);
        var protector = OperatingSystem.IsWindows()
            ? (ISecretProtector)new WindowsDpapiSecretProtector()
            : new UnixFileModeSecretProtector();
        var authSvc = new BearerTokenAuthService(paths, protector, opts, NullLogger<BearerTokenAuthService>.Instance);
        await authSvc.EnsureInitializedAsync();

        var dbOptions = new DbContextOptionsBuilder<HaspraDbContext>()
            .UseSqlite($"Data Source={paths.DatabaseFilePath};Mode=ReadWriteCreate;Pooling=False")
            .Options;
        var dbFactory = new TestDbFactory(dbOptions);
        var initializer = new DbFirstSchemaInitializer(dbFactory, paths, pathGuard, opts, NullLogger<DbFirstSchemaInitializer>.Instance);
        await initializer.InitializeAsync();

        var prevDataDir = Environment.GetEnvironmentVariable("HASPRA_DATA_DIR");
        var prevOut = Console.Out;
        using var capturedOut = new StringWriter();
        int exitCode;
        try
        {
            Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", dataDir);
            Console.SetOut(capturedOut);
            exitCode = await HaspraHostEntryPoint.RunAsync(["doctor", "--json"]);
        }
        finally
        {
            Console.SetOut(prevOut);
            Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", prevDataDir);
        }

        Assert.True(exitCode is 0 or 2, $"Expected exit code 0 (OK) or 2 (WARN), got {exitCode}. Output: {capturedOut}");

        var rawStdout = capturedOut.ToString().Trim();
        Assert.StartsWith("{", rawStdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", rawStdout, StringComparison.Ordinal);
        Assert.DoesNotContain("info:", rawStdout, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(rawStdout);
        var checks = doc.RootElement.GetProperty("checks").EnumerateArray().ToList();
        Assert.Contains(checks, c => c.GetProperty("id").GetString() == "workspace.demo");
    }

    private sealed class TestDbFactory(DbContextOptions<HaspraDbContext> options) : IDbContextFactory<HaspraDbContext>
    {
        public HaspraDbContext CreateDbContext() => new(options);
    }
}
