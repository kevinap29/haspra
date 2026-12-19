using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using FluentValidation;
using Haspra.Core;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Haspra.Core.Features.McpTools;
using Haspra.Core.Features.Workspaces;
using Haspra.Core.Mediator;
using Haspra.Execution;
using Haspra.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Haspra.Tests;

public sealed class MediatorAndDatabaseTests : IDisposable
{
    private readonly TestWorkspaceFixture _fixture = new();

    [Fact]
    public async Task DbFirstSchemaInitializer_IsIdempotent_AndSetsWalAndPragmasOnParallelConnections()
    {
        using var sp = _fixture.BuildServices();
        var init = sp.GetRequiredService<DbFirstSchemaInitializer>();

        await init.InitializeAsync();
        await init.InitializeAsync();

        var factory = sp.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
        var tasks = Enumerable.Range(0, 6).Select(async _ =>
        {
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.OpenConnectionAsync();
            var conn = db.Database.GetDbConnection();

            await using var cmdMode = conn.CreateCommand();
            cmdMode.CommandText = "PRAGMA journal_mode;";
            Assert.Equal("wal", (await cmdMode.ExecuteScalarAsync())?.ToString()?.ToLowerInvariant());

            await using var cmdSync = conn.CreateCommand();
            cmdSync.CommandText = "PRAGMA synchronous;";
            Assert.Equal(1, Convert.ToInt32(await cmdSync.ExecuteScalarAsync())); // 1 == NORMAL

            await using var cmdFk = conn.CreateCommand();
            cmdFk.CommandText = "PRAGMA foreign_keys;";
            Assert.Equal(1, Convert.ToInt32(await cmdFk.ExecuteScalarAsync()));

            await using var cmdBusy = conn.CreateCommand();
            cmdBusy.CommandText = "PRAGMA busy_timeout;";
            Assert.Equal(5000, Convert.ToInt32(await cmdBusy.ExecuteScalarAsync()));
        });

        await Task.WhenAll(tasks);

        await using var checkDb = await factory.CreateDbContextAsync();
        Assert.Equal(1, await checkDb.Workspaces.CountAsync());
    }

    [Fact]
    public async Task DbFirstSchemaInitializer_RejectsProtectedSeedRootPath_FailFast()
    {
        using var sp = _fixture.BuildServices(opts =>
        {
            opts.Workspaces =
            [
                new WorkspaceSeedOptions
                {
                    Alias = "illegal",
                    RootPath = _fixture.DataDir,
                    Enabled = true
                }
            ];
        });

        var init = sp.GetRequiredService<DbFirstSchemaInitializer>();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => init.InitializeAsync());
        Assert.Contains("PATH_ESCAPE", ex.Message);
    }

    [Fact]
    public async Task PipelineOrder_AndCorrelationRequestId_MatchesAcrossLoggingAuditAndBroadcast()
    {
        var events = new ConcurrentQueue<string>();
        var logMessages = new ConcurrentQueue<string>();
        var broadcasted = new ConcurrentQueue<(string EventName, object Payload)>();

        var services = new ServiceCollection();
        services.AddLogging(b =>
        {
            b.SetMinimumLevel(LogLevel.Information);
            b.AddProvider(new CapturingLoggerProvider(msg =>
            {
                logMessages.Enqueue(msg);
                if (msg.Contains("Haspra slice started:", StringComparison.Ordinal)) events.Enqueue("logging:start");
                else if (msg.Contains("Haspra slice succeeded:", StringComparison.Ordinal)) events.Enqueue("logging:end");
            }));
        });
        services.Configure<HaspraOptions>(opts =>
        {
            opts.Workspaces =
            [
                new WorkspaceSeedOptions
                {
                    Alias = "demo",
                    RootPath = _fixture.WorkspaceDir,
                    Enabled = true
                }
            ];
        });

        services.AddHaspraSecurity(overrideDataDir: _fixture.DataDir);
        services.AddHaspraCore();
        services.AddHaspraExecution();
        services.AddSingleton<IHaspraEventBroadcaster>(new CapturingEventBroadcaster((name, payload) =>
        {
            events.Enqueue("audit:broadcast");
            broadcasted.Enqueue((name, payload));
        }));

        services.AddScoped<IValidator<ProbeMcpRequest>>(_ => new ProbeValidator(() => events.Enqueue("validation")));
        services.AddScoped<IRequestHandler<ProbeMcpRequest, Result<string>>>(_ => new ProbeHandler(() => events.Enqueue("handler")));

        using var sp = services.BuildServiceProvider();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var result = await mediator.SendAsync(new ProbeMcpRequest("demo"));

        Assert.True(result.IsSuccess);

        var trace = events.ToArray();
        Assert.Equal(["logging:start", "validation", "handler", "audit:broadcast", "logging:end"], trace);

        var factory = sp.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var auditRow = await db.AuditEntries.AsNoTracking().SingleAsync(a => a.Tool == "probe_tool");

        // Verify RequestId in LoggingBehavior matches audit_entries.request_id
        var startLog = Assert.Single(logMessages, m => m.Contains("Haspra slice started: ProbeMcpRequest", StringComparison.Ordinal));
        var match = Regex.Match(startLog, @"RequestId=([a-f0-9]{12})");
        Assert.True(match.Success);
        Assert.Equal(match.Groups[1].Value, auditRow.RequestId);

        // Verify AuditBehavior broadcasts structured AuditEntryDto (not raw entity)
        var (evtName, payload) = Assert.Single(broadcasted);
        Assert.Equal("audit_entry", evtName);
        var dto = Assert.IsType<AuditEntryDto>(payload);
        Assert.Equal(auditRow.RequestId, dto.RequestId);
        Assert.Equal("ALLOWED", dto.Decision);
        Assert.NotNull(dto.Details);
        Assert.False(string.IsNullOrWhiteSpace(dto.Details.DecisionReason));
    }

    [Fact]
    public async Task ValidationBehavior_ReturnsValidationFailedResult_WithoutThrowing()
    {
        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var result = await mediator.SendAsync(new BatchSearchQuery("", []));

        Assert.True(result.IsFailure);
        Assert.Equal(HaspraErrorCodes.ValidationFailed, result.Error!.ErrorCode);
        Assert.Equal(1, result.Error.Gate);
        Assert.NotNull(result.Error.ValidationErrors);
    }

    [Fact]
    public async Task SecurityGateBehavior_PauseSwitchBlocksReadOnlyTools_AndAuditRecordsEntry()
    {
        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        sp.GetRequiredService<ISystemControlState>().SetPaused(true);

        using var scope = sp.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var result = await mediator.SendAsync(new ListWorkspacesQuery());

        Assert.True(result.IsFailure);
        Assert.Equal(HaspraErrorCodes.HaspraPaused, result.Error!.ErrorCode);
        Assert.Equal(1, result.Error.Gate);

        var factory = sp.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var audit = await db.AuditEntries.AsNoTracking().FirstOrDefaultAsync(a => a.Tool == "list_workspaces");
        Assert.NotNull(audit);
        Assert.Equal("BLOCKED", audit.Decision);
        Assert.Equal(HaspraErrorCodes.HaspraPaused, audit.ErrorCode);
    }

    [Fact]
    public async Task WorkspacePersistence_CanonicalizesSymlinkOrJunctionRootPath_AcrossSeedCreateAndUpdate()
    {
        var realSeedDir = Path.Combine(_fixture.TempRoot, "real-seed-ws");
        var realCreateDir = Path.Combine(_fixture.TempRoot, "real-create-ws");
        var realUpdateDir = Path.Combine(_fixture.TempRoot, "real-update-ws");
        Directory.CreateDirectory(realSeedDir);
        Directory.CreateDirectory(realCreateDir);
        Directory.CreateDirectory(realUpdateDir);

        var linkSeedDir = Path.Combine(_fixture.TempRoot, "link-seed-ws");
        var linkCreateDir = Path.Combine(_fixture.TempRoot, "link-create-ws");
        var linkUpdateDir = Path.Combine(_fixture.TempRoot, "link-update-ws");
        CreateDirectoryLinkOrJunction(linkSeedDir, realSeedDir);
        CreateDirectoryLinkOrJunction(linkCreateDir, realCreateDir);
        CreateDirectoryLinkOrJunction(linkUpdateDir, realUpdateDir);

        using var sp = _fixture.BuildServices(opts =>
        {
            opts.Workspaces =
            [
                new WorkspaceSeedOptions
                {
                    Alias = "seed-ws",
                    RootPath = linkSeedDir,
                    Enabled = true
                }
            ];
        });

        var pathGuard = sp.GetRequiredService<IWorkspacePathGuard>();
        var expectedSeed = pathGuard.ValidateWorkspaceRootPath(realSeedDir).ResolvedFullPath!;
        var expectedCreate = pathGuard.ValidateWorkspaceRootPath(realCreateDir).ResolvedFullPath!;
        var expectedUpdate = pathGuard.ValidateWorkspaceRootPath(realUpdateDir).ResolvedFullPath!;

        var init = sp.GetRequiredService<DbFirstSchemaInitializer>();
        await init.InitializeAsync();

        var factory = sp.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
        var pathComparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var seeded = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Alias == "seed-ws");
            Assert.Equal(expectedSeed, seeded.RootPath);
            Assert.False(string.Equals(Path.GetFullPath(linkSeedDir), seeded.RootPath, pathComparison));
        }

        using (var scope = sp.CreateScope())
        {
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            var created = await mediator.SendAsync(new CreateWorkspaceCommand(
                Alias: "linked-ws",
                RootPath: linkCreateDir,
                Enabled: true,
                Policy: "AskApprove",
                AutoApproveOverride: "FollowGlobal"));
            Assert.True(created.IsSuccess, created.Error?.Message);
            Assert.Equal(expectedCreate, created.Value!.RootPath);
        }

        await using (var db = await factory.CreateDbContextAsync())
        {
            var row = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Alias == "linked-ws");
            Assert.Equal(expectedCreate, row.RootPath);
            Assert.False(string.Equals(Path.GetFullPath(linkCreateDir), row.RootPath, pathComparison));
        }

        using (var scope = sp.CreateScope())
        {
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            var updated = await mediator.SendAsync(new UpdateWorkspaceCommand(
                Alias: "linked-ws",
                RootPath: linkUpdateDir,
                Enabled: true,
                Policy: "AskApprove",
                AutoApproveOverride: "FollowGlobal"));
            Assert.True(updated.IsSuccess, updated.Error?.Message);
            Assert.Equal(expectedUpdate, updated.Value!.RootPath);
        }

        await using (var db = await factory.CreateDbContextAsync())
        {
            var row = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Alias == "linked-ws");
            Assert.Equal(expectedUpdate, row.RootPath);
            Assert.False(string.Equals(Path.GetFullPath(linkUpdateDir), row.RootPath, pathComparison));
        }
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

    [Fact]
    public async Task DbFirstSchemaInitializer_CanonicalizesPreExistingSymlinkWorkspaceRow_OnUpgradeStartup()
    {
        var realLegacyDir = Path.Combine(_fixture.TempRoot, "real-legacy-ws");
        Directory.CreateDirectory(realLegacyDir);
        var linkLegacyDir = Path.Combine(_fixture.TempRoot, "link-legacy-ws");
        CreateDirectoryLinkOrJunction(linkLegacyDir, realLegacyDir);

        using var sp = _fixture.BuildServices(opts =>
        {
            opts.Workspaces = [];
        });

        var init = sp.GetRequiredService<DbFirstSchemaInitializer>();
        var factory = sp.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
        var pathGuard = sp.GetRequiredService<IWorkspacePathGuard>();
        var expectedCanonical = pathGuard.ValidateWorkspaceRootPath(realLegacyDir).ResolvedFullPath!;
        var pathComparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        // First initialize empty schema, then simulate pre-upgrade DB rows (one valid symlink, one invalid protected row)
        await init.InitializeAsync();

        const string legacyTimestamp = "2025-01-01T00:00:00.0000000Z";
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Workspaces.Add(new WorkspaceEntity
            {
                Alias = "legacy-link",
                RootPath = linkLegacyDir,
                Enabled = true,
                Policy = "AskApprove",
                AutoApproveOverride = "FollowGlobal",
                ProtectedBranchesJson = "[\"main\"]",
                CreatedUtc = legacyTimestamp,
                UpdatedUtc = legacyTimestamp
            });
            db.Workspaces.Add(new WorkspaceEntity
            {
                Alias = "legacy-bad",
                RootPath = _fixture.DataDir,
                Enabled = true,
                Policy = "AskApprove",
                AutoApproveOverride = "FollowGlobal",
                ProtectedBranchesJson = "[\"main\"]",
                CreatedUtc = legacyTimestamp,
                UpdatedUtc = legacyTimestamp
            });
            await db.SaveChangesAsync();
        }

        // Upgrade startup must canonicalize valid symlink row and skip invalid row without crashing startup
        await init.InitializeAsync();

        string upgradedTimestamp;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var upgraded = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Alias == "legacy-link");
            Assert.Equal(expectedCanonical, upgraded.RootPath);
            Assert.False(string.Equals(Path.GetFullPath(linkLegacyDir), upgraded.RootPath, pathComparison));
            Assert.NotEqual(legacyTimestamp, upgraded.UpdatedUtc);
            upgradedTimestamp = upgraded.UpdatedUtc;

            var badRow = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Alias == "legacy-bad");
            Assert.Equal(_fixture.DataDir, badRow.RootPath);
            Assert.Equal(legacyTimestamp, badRow.UpdatedUtc);
        }

        // Subsequent startup is idempotent (does not mutate already-canonical row)
        await init.InitializeAsync();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var upgradedAgain = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Alias == "legacy-link");
            Assert.Equal(expectedCanonical, upgradedAgain.RootPath);
            Assert.Equal(upgradedTimestamp, upgradedAgain.UpdatedUtc);
        }
    }

    [Fact]
    public async Task SecurityGateBehavior_RejectsProtectedWorkspaceRoot_EvenWhenTargetRelativePathsIsEmpty()
    {
        using var sp = _fixture.BuildServices(opts =>
        {
            opts.Workspaces = [];
        });

        var init = sp.GetRequiredService<DbFirstSchemaInitializer>();
        await init.InitializeAsync();

        var factory = sp.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
        var now = DateTime.UtcNow.ToString("O");

        // 1. Legacy bad row pointing directly into protected DataDir
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Workspaces.Add(new WorkspaceEntity
            {
                Alias = "legacy-datadir",
                RootPath = _fixture.DataDir,
                Enabled = true,
                Policy = "AskApprove",
                AutoApproveOverride = "FollowGlobal",
                ProtectedBranchesJson = "[\"main\"]",
                CreatedUtc = now,
                UpdatedUtc = now
            });
            await db.SaveChangesAsync();
        }

        // 2. Previously valid workspace whose directory is replaced on disk by a symlink/junction into DataDir
        var mutableWsDir = Path.Combine(_fixture.TempRoot, "repointed-ws");
        Directory.CreateDirectory(mutableWsDir);
        using (var scope = sp.CreateScope())
        {
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            var created = await mediator.SendAsync(new CreateWorkspaceCommand(
                Alias: "repointed-ws",
                RootPath: mutableWsDir,
                Enabled: true,
                Policy: "AskApprove",
                AutoApproveOverride: "FollowGlobal"));
            Assert.True(created.IsSuccess, created.Error?.Message);
        }

        Directory.Delete(mutableWsDir);
        CreateDirectoryLinkOrJunction(mutableWsDir, _fixture.DataDir);

        // Both empty-TargetRelativePaths MCP queries (git_status_diff & batch_search with path: null) must be blocked at Gate 2
        foreach (var alias in new[] { "legacy-datadir", "repointed-ws" })
        {
            using var scope = sp.CreateScope();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

            var gitQuery = new GitStatusDiffQuery(alias, "status", Path: null);
            Assert.Empty(gitQuery.TargetRelativePaths);
            var gitRes = await mediator.SendAsync(gitQuery);
            Assert.True(gitRes.IsFailure, $"Expected GitStatusDiffQuery on '{alias}' to fail.");
            Assert.Equal(HaspraErrorCodes.PathEscape, gitRes.Error!.ErrorCode);
            Assert.Equal(2, gitRes.Error.Gate);

            var searchQuery = new BatchSearchQuery(alias, [new BatchSearchQueryItem("text", "secret", Path: null)]);
            Assert.Empty(searchQuery.TargetRelativePaths);
            var searchRes = await mediator.SendAsync(searchQuery);
            Assert.True(searchRes.IsFailure, $"Expected BatchSearchQuery on '{alias}' to fail.");
            Assert.Equal(HaspraErrorCodes.PathEscape, searchRes.Error!.ErrorCode);
            Assert.Equal(2, searchRes.Error.Gate);
        }
    }

    [Fact]
    public async Task WorkspaceCrudCommands_RejectSymlinkToRegularFile_AndDanglingSymlink()
    {
        using var sp = _fixture.BuildServices();
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        // 1. Dangling directory symlink/junction (cross-platform, works on unprivileged Windows too)
        var ephemeralTargetDir = Path.Combine(_fixture.TempRoot, "ephemeral-target-dir");
        Directory.CreateDirectory(ephemeralTargetDir);
        var danglingDirLink = Path.Combine(_fixture.TempRoot, "dangling-dir-link");
        CreateDirectoryLinkOrJunction(danglingDirLink, ephemeralTargetDir);
        Directory.Delete(ephemeralTargetDir);

        using (var scope = sp.CreateScope())
        {
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

            var createDangling = await mediator.SendAsync(new CreateWorkspaceCommand(
                Alias: "dangling-ws",
                RootPath: danglingDirLink,
                Enabled: true,
                Policy: "AskApprove",
                AutoApproveOverride: "FollowGlobal"));
            Assert.True(createDangling.IsFailure);
            Assert.Equal(HaspraErrorCodes.PathEscape, createDangling.Error!.ErrorCode);
            Assert.Equal(2, createDangling.Error.Gate);

            var updateDangling = await mediator.SendAsync(new UpdateWorkspaceCommand(
                Alias: "demo",
                RootPath: danglingDirLink,
                Enabled: true,
                Policy: "AskApprove",
                AutoApproveOverride: "FollowGlobal"));
            Assert.True(updateDangling.IsFailure);
            Assert.Equal(HaspraErrorCodes.PathEscape, updateDangling.Error!.ErrorCode);
            Assert.Equal(2, updateDangling.Error.Gate);
        }

        // 2. Regular file & symlink pointing to a regular file (not a directory)
        var regularFile = Path.Combine(_fixture.TempRoot, "not-a-directory.txt");
        await File.WriteAllTextAsync(regularFile, "plain file");

        using (var scope = sp.CreateScope())
        {
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

            var createRegularFile = await mediator.SendAsync(new CreateWorkspaceCommand(
                Alias: "file-direct-ws",
                RootPath: regularFile,
                Enabled: true,
                Policy: "AskApprove",
                AutoApproveOverride: "FollowGlobal"));
            Assert.True(createRegularFile.IsFailure);
            Assert.Equal(HaspraErrorCodes.PathNotFound, createRegularFile.Error!.ErrorCode);
            Assert.Equal(2, createRegularFile.Error.Gate);

            var updateRegularFile = await mediator.SendAsync(new UpdateWorkspaceCommand(
                Alias: "demo",
                RootPath: regularFile,
                Enabled: true,
                Policy: "AskApprove",
                AutoApproveOverride: "FollowGlobal"));
            Assert.True(updateRegularFile.IsFailure);
            Assert.Equal(HaspraErrorCodes.PathNotFound, updateRegularFile.Error!.ErrorCode);
            Assert.Equal(2, updateRegularFile.Error.Gate);
        }

        var symlinkToFile = Path.Combine(_fixture.TempRoot, "symlink-to-file");
        var danglingFileSymlink = Path.Combine(_fixture.TempRoot, "dangling-file-symlink");
        var createdFileSymlinks = false;
        try
        {
            File.CreateSymbolicLink(symlinkToFile, regularFile);
            File.CreateSymbolicLink(danglingFileSymlink, Path.Combine(_fixture.TempRoot, "never-created.txt"));
            createdFileSymlinks = true;
        }
        catch when (OperatingSystem.IsWindows())
        {
            // Unprivileged Windows runner without Developer Mode may disallow file symlinks;
            // dangling directory junction and regular-file assertions above still execute unconditionally.
        }

        if (createdFileSymlinks)
        {
            using var scope = sp.CreateScope();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

            var createFileLink = await mediator.SendAsync(new CreateWorkspaceCommand(
                Alias: "file-link-ws",
                RootPath: symlinkToFile,
                Enabled: true,
                Policy: "AskApprove",
                AutoApproveOverride: "FollowGlobal"));
            Assert.True(createFileLink.IsFailure);
            Assert.Equal(HaspraErrorCodes.PathNotFound, createFileLink.Error!.ErrorCode);
            Assert.Equal(2, createFileLink.Error.Gate);

            var updateFileLink = await mediator.SendAsync(new UpdateWorkspaceCommand(
                Alias: "demo",
                RootPath: symlinkToFile,
                Enabled: true,
                Policy: "AskApprove",
                AutoApproveOverride: "FollowGlobal"));
            Assert.True(updateFileLink.IsFailure);
            Assert.Equal(HaspraErrorCodes.PathNotFound, updateFileLink.Error!.ErrorCode);
            Assert.Equal(2, updateFileLink.Error.Gate);

            var createDanglingFile = await mediator.SendAsync(new CreateWorkspaceCommand(
                Alias: "dangling-file-ws",
                RootPath: danglingFileSymlink,
                Enabled: true,
                Policy: "AskApprove",
                AutoApproveOverride: "FollowGlobal"));
            Assert.True(createDanglingFile.IsFailure);
            Assert.Equal(HaspraErrorCodes.PathEscape, createDanglingFile.Error!.ErrorCode);
            Assert.Equal(2, createDanglingFile.Error.Gate);

            var updateDanglingFile = await mediator.SendAsync(new UpdateWorkspaceCommand(
                Alias: "demo",
                RootPath: danglingFileSymlink,
                Enabled: true,
                Policy: "AskApprove",
                AutoApproveOverride: "FollowGlobal"));
            Assert.True(updateDanglingFile.IsFailure);
            Assert.Equal(HaspraErrorCodes.PathEscape, updateDanglingFile.Error!.ErrorCode);
            Assert.Equal(2, updateDanglingFile.Error.Gate);
        }
    }

    public void Dispose() => _fixture.Dispose();

    private sealed record ProbeMcpRequest(string WorkspaceAlias) : IRequest<Result<string>>, IMcpToolRequest
    {
        public string ToolName => "probe_tool";
        public IReadOnlyList<string> TargetRelativePaths => [];
    }

    private sealed class ProbeValidator : AbstractValidator<ProbeMcpRequest>
    {
        public ProbeValidator(Action onValidate)
        {
            RuleFor(x => x.WorkspaceAlias).Must(_ =>
            {
                onValidate();
                return true;
            });
        }
    }

    private sealed class ProbeHandler(Action onHandle) : IRequestHandler<ProbeMcpRequest, Result<string>>
    {
        public Task<Result<string>> HandleAsync(ProbeMcpRequest request, CancellationToken ct = default)
        {
            onHandle();
            return Task.FromResult(Result<string>.Success("ok"));
        }
    }

    private sealed class CapturingEventBroadcaster(Action<string, object> onPublish) : IHaspraEventBroadcaster
    {
        public Task PublishAsync(string eventName, object payload, CancellationToken ct = default)
        {
            onPublish(eventName, payload);
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingLoggerProvider(Action<string> onLog) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(onLog);
        public void Dispose() { }

        private sealed class CapturingLogger(Action<string> onLog) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                onLog(formatter(state, exception));
        }
    }
}
