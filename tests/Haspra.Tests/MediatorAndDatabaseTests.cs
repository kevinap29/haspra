using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Features.McpTools;
using Haspra.Core.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
            await using var conn = db.Database.GetDbConnection();

            await using var cmdMode = conn.CreateCommand();
            cmdMode.CommandText = "PRAGMA journal_mode;";
            Assert.Equal("wal", (await cmdMode.ExecuteScalarAsync())?.ToString()?.ToLowerInvariant());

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
}
