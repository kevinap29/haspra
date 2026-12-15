using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.Json;
using System.Threading.Channels;
using Haspra.Core.Common;

namespace Haspra.Host.Services;

public sealed record SseEventEnvelope(
    long Sequence,
    string EventId,
    string EventName,
    string DataJson);

public sealed class SseEventHub(IOutputRedactor outputRedactor) : IHaspraEventBroadcaster
{
    private const int RingBufferCapacity = 512;
    private const int SubscriberChannelCapacity = 256;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly object _historySync = new();
    private readonly Queue<SseEventEnvelope> _history = new(RingBufferCapacity);
    private readonly ConcurrentDictionary<Guid, Channel<SseEventEnvelope>> _subscribers = new();
    private long _sequence;

    public string BootId { get; } = Guid.NewGuid().ToString("N")[..8];

    [EditorBrowsable(EditorBrowsableState.Never)]
    public TimeSpan KeepaliveInterval { get; set; } = TimeSpan.FromSeconds(15);

    public string CurrentEventId
    {
        get
        {
            lock (_historySync)
            {
                return $"{BootId}:{_sequence}";
            }
        }
    }

    public Task PublishAsync(string eventName, object payload, CancellationToken ct = default)
    {
        var json = outputRedactor.Redact(JsonSerializer.Serialize(payload, JsonOptions));

        SseEventEnvelope envelope;
        lock (_historySync)
        {
            _sequence++;
            envelope = new SseEventEnvelope(
                Sequence: _sequence,
                EventId: $"{BootId}:{_sequence}",
                EventName: eventName,
                DataJson: json);

            if (_history.Count >= RingBufferCapacity)
            {
                _history.Dequeue();
            }

            _history.Enqueue(envelope);
        }

        foreach (var kv in _subscribers)
        {
            kv.Value.Writer.TryWrite(envelope);
        }

        return Task.CompletedTask;
    }

    public ChannelReader<SseEventEnvelope> Subscribe(
        string? lastEventId,
        out Guid subscriberId,
        out bool needsSnapshot,
        out IReadOnlyList<SseEventEnvelope> replayEvents,
        out string snapshotEventId)
    {
        subscriberId = Guid.NewGuid();
        var channel = Channel.CreateBounded<SseEventEnvelope>(new BoundedChannelOptions(SubscriberChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        // Register subscriber BEFORE capturing replay/snapshot cursor so zero events are missed in the gap
        _subscribers[subscriberId] = channel;

        lock (_historySync)
        {
            snapshotEventId = $"{BootId}:{_sequence}";

            if (TryParseLastEventId(lastEventId, out var clientBootId, out var clientSeq) &&
                string.Equals(clientBootId, BootId, StringComparison.Ordinal) &&
                clientSeq >= 0 &&
                clientSeq <= _sequence)
            {
                if (_history.Count == 0)
                {
                    if (clientSeq == _sequence)
                    {
                        needsSnapshot = false;
                        replayEvents = [];
                        return channel.Reader;
                    }
                }
                else
                {
                    var oldestSeq = _history.Peek().Sequence;
                    if (clientSeq >= oldestSeq - 1)
                    {
                        needsSnapshot = false;
                        replayEvents = _history.Where(e => e.Sequence > clientSeq).ToList();
                        return channel.Reader;
                    }
                }
            }

            needsSnapshot = true;
            replayEvents = [];
        }

        return channel.Reader;
    }

    public void Unsubscribe(Guid subscriberId)
    {
        if (_subscribers.TryRemove(subscriberId, out var channel))
        {
            channel.Writer.TryComplete();
        }
    }

    private static bool TryParseLastEventId(string? raw, out string bootId, out long seq)
    {
        bootId = string.Empty;
        seq = -1;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var trimmed = raw.Trim();
        var sep = trimmed.IndexOf(':');
        if (sep <= 0 || sep == trimmed.Length - 1) return false;

        bootId = trimmed[..sep];
        return long.TryParse(trimmed[(sep + 1)..], out seq);
    }
}
