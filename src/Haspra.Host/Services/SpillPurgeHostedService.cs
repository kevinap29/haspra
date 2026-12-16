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
    ILogger<SpillPurgeHostedService> logger,
    IHostApplicationLifetime? lifetime = null) : IHostedService
{
    private int _stopped;
    private int _finalized;
    private bool _registeredStoppedCallback;
    private CancellationTokenRegistration _stoppedRegistration;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (lifetime is not null && !_registeredStoppedCallback)
        {
            _registeredStoppedCallback = true;
            _stoppedRegistration = lifetime.ApplicationStopped.Register(() =>
            {
                FinalizeWalAndSpillsAsync().GetAwaiter().GetResult();
            });
        }

        return Task.CompletedTask;
    }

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

        // Fallback for direct StopAsync invocation in unit tests (when ApplicationStopped will not fire)
        if (!_registeredStoppedCallback)
        {
            await FinalizeWalAndSpillsAsync().ConfigureAwait(false);
        }
    }

    private async Task FinalizeWalAndSpillsAsync()
    {
        if (Interlocked.Exchange(ref _finalized, 1) == 1)
        {
            return;
        }

        // 3. Checkpoint & close SQLite WAL connections cleanly (after Kestrel drains active requests)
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
        try { _stoppedRegistration.Dispose(); } catch { }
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
