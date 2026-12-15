using Haspra.Core.Common;

namespace Haspra.Host.Services;

public sealed class NoOpEventBroadcaster : IHaspraEventBroadcaster
{
    public Task PublishAsync(string eventName, object payload, CancellationToken ct = default) =>
        Task.CompletedTask;
}
