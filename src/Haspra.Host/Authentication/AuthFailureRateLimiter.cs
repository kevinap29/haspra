using System.Collections.Concurrent;

namespace Haspra.Host.Authentication;

public sealed class AuthFailureRateLimiter
{
    private const int MaxFailuresPerWindow = 10;
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
    private const int MaxBuckets = 10_000;

    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);

    public bool IsRateLimited(string clientIp)
    {
        if (!_buckets.TryGetValue(clientIp, out var bucket)) return false;
        lock (bucket)
        {
            Prune(bucket, DateTime.UtcNow);
            return bucket.FailuresUtc.Count >= MaxFailuresPerWindow;
        }
    }

    public bool RecordFailureAndCheckLimited(string clientIp)
    {
        var now = DateTime.UtcNow;
        if (_buckets.Count >= MaxBuckets && !_buckets.ContainsKey(clientIp))
        {
            EvictStaleBuckets(now);
            if (_buckets.Count >= MaxBuckets) return true;
        }

        var bucket = _buckets.GetOrAdd(clientIp, static _ => new Bucket());
        lock (bucket)
        {
            Prune(bucket, now);
            bucket.FailuresUtc.Enqueue(now);
            bucket.LastActivityUtc = now;
            return bucket.FailuresUtc.Count > MaxFailuresPerWindow;
        }
    }

    public void Reset() => _buckets.Clear();

    private static void Prune(Bucket bucket, DateTime now)
    {
        var cutoff = now - Window;
        while (bucket.FailuresUtc.Count > 0 && bucket.FailuresUtc.Peek() < cutoff)
            bucket.FailuresUtc.Dequeue();
    }

    private void EvictStaleBuckets(DateTime now)
    {
        var cutoff = now - Window;
        foreach (var kvp in _buckets)
        {
            bool isStale;
            lock (kvp.Value)
            {
                isStale = kvp.Value.LastActivityUtc < cutoff;
            }

            if (isStale)
            {
                _buckets.TryRemove(kvp.Key, out _);
            }
        }
    }

    private sealed class Bucket
    {
        public Queue<DateTime> FailuresUtc { get; } = new();
        public DateTime LastActivityUtc { get; set; } = DateTime.UtcNow;
    }
}
