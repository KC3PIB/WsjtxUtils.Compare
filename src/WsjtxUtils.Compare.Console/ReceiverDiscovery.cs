using System.Net;
using Microsoft.Extensions.Logging;
using WsjtxUtils.Compare.Common;

namespace WsjtxUtils.Compare.ConsoleApp;

internal readonly record struct DiscoveredReceiver(string Id, string Endpoint, DateTimeOffset LastSeen,
    Tuning? Tuning, bool Transmitting);

internal sealed class ReceiverDiscovery(TimeSpan receiverTimeout)
{
    private const int Limit = 32;
    private readonly TimeSpan _retention = receiverTimeout > TimeSpan.FromMinutes(2) ? receiverTimeout : TimeSpan.FromMinutes(2);
    private readonly object _gate = new();
    private readonly Dictionary<(string Id, string Endpoint), DiscoveredReceiver> _receivers = [];

    public async Task ListenAsync(IPAddress address, int port, ILogger logger, CancellationToken cancellationToken)
    {
        using var socket = CaptureListener.Bind(address, port, logger);
        await CaptureListener.RunAsync(socket, Observe, TimeProvider.System, DateTimeOffset.UtcNow, logger, cancellationToken)
            .ConfigureAwait(false);
    }

    public DiscoveredReceiver[] Snapshot(DateTimeOffset now)
    {
        lock (_gate)
            return _receivers.Values.Where(r => now - r.LastSeen < _retention)
                .OrderBy(r => r.Id, StringComparer.Ordinal).ThenBy(r => r.Endpoint, StringComparer.Ordinal).ToArray();
    }

    internal ValueTask Observe(SessionEvent entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Id) || entry.Id.Any(char.IsControl))
            return ValueTask.CompletedTask;

        lock (_gate)
        {
            var key = (entry.Id, entry.Endpoint);
            if (entry.Closed)
            {
                _receivers.Remove(key);
                return ValueTask.CompletedTask;
            }
            var seen = _receivers.TryGetValue(key, out var previous);
            if (!seen && _receivers.Count >= Limit)
            {
                var oldest = _receivers.Values.MinBy(r => r.LastSeen);
                _receivers.Remove((oldest.Id, oldest.Endpoint));
            }
            // A heartbeat after a timeout establishes presence only. Tuning requires fresh status.
            if (seen && entry.At - previous.LastSeen >= receiverTimeout)
                previous = default;
            _receivers[key] = new DiscoveredReceiver(entry.Id, entry.Endpoint, entry.At,
                entry.Status is { } status ? Tuning.From(status) : previous.Tuning,
                entry.Status?.Transmitting ?? previous.Transmitting);
        }
        return ValueTask.CompletedTask;
    }
}
