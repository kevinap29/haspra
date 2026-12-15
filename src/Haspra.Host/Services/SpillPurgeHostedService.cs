using Haspra.Core.Common;
using Haspra.Core.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Haspra.Host.Services;

public sealed class SpillPurgeHostedService(
    IApprovalGateService approvalGateService,
    IActiveProcessRegistry activeProcessRegistry,
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    ISpillCacheStore spillCacheStore,
    ILogger<SpillPurgeHostedService> logger) : IHostedService
{
    private int _stopped;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 1)
        {
            return;
        }

        SafeLogInformation("Starting Haspra graceful shutdown sequence.");

        // 1. Reject all pending Gate 4 approvals
        try
        {
            await approvalGateService
                .RejectAllPendingAsync("Haspra server shutting down.", CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            SafeLogWarning(ex, "Error rejecting pending Gate 4 approvals during graceful shutdown.");
        }

        // 2. Kill all active child process trees
        try
        {
            await activeProcessRegistry.KillAllAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            SafeLogWarning(ex, "Error terminating active process trees during graceful shutdown.");
        }

        // 3. Checkpoint & close SQLite WAL connections cleanly
        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            await db.Database.OpenConnectionAsync(CancellationToken.None).ConfigureAwait(false);
            await using (var cmd = db.Database.GetDbConnection().CreateCommand())
            {
                cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                await cmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }
            await db.Database.CloseConnectionAsync().ConfigureAwait(false);
            SqliteConnection.ClearAllPools();
        }
        catch (ObjectDisposedException)
        {
            SqliteConnection.ClearAllPools();
        }
        catch (Exception ex)
        {
            SqliteConnection.ClearAllPools();
            SafeLogWarning(ex, "Error checkpointing SQLite WAL during graceful shutdown.");
        }

        // 4. Purge <cache>/spills/
        SafeLogInformation("Purging Haspra spill cache on graceful shutdown.");
        spillCacheStore.PurgeAll();
    }

    private void SafeLogInformation(string message)
    {
        try
        {
            logger.LogInformation("{Message}", message);
        }
        catch
        {
        }
    }

    private void SafeLogWarning(Exception ex, string message)
    {
        try
        {
            logger.LogWarning(ex, "{Message}", message);
        }
        catch
        {
        }
    }
}
