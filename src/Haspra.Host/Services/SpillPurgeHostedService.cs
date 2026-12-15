using Haspra.Core.Common;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Haspra.Host.Services;

public sealed class SpillPurgeHostedService(
    ISpillCacheStore spillCacheStore,
    ILogger<SpillPurgeHostedService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Purging Haspra spill cache on graceful shutdown.");
        spillCacheStore.PurgeAll();
        return Task.CompletedTask;
    }
}
