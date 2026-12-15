using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using FluentValidation;
using Haspra.Core;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Features.McpTools;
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
