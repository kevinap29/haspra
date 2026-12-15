using Haspra.Core.Common;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Haspra.Host.Services;

public sealed class AuditRetentionHostedService(
    IAuditRetentionPruner pruner,
    ILogger<AuditRetentionHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan PruneInterval = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await TryPruneOnceAsync(stoppingToken).ConfigureAwait(false);

        using var timer = new PeriodicTimer(PruneInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await TryPruneOnceAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task TryPruneOnceAsync(CancellationToken ct)
    {
        try
        {
            await pruner.PruneAsync(maxAgeDays: 30, maxRows: 50_000, ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Background audit retention prune cycle failed.");
        }
    }
}
