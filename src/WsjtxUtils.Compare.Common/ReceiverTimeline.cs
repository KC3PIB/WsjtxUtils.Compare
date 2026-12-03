using WsjtxUtils.WsjtxMessages.Messages;

namespace WsjtxUtils.Compare.Common;

internal sealed record Tuning(ulong DialHz, string Mode, string SubMode, double Period, bool FastMode)
{
    public bool IsSupported => DialHz > 0 && Period > 0;

    public static Tuning From(Status status)
    {
        var mode = Radio.Normalize(status.Mode);
        return new Tuning(status.DialFrequencyInHz, mode, Radio.Normalize(status.SubMode),
            Radio.Period(mode, status.TRPeriod), status.FastMode);
    }
}

internal sealed record ReceiverState(string Description, Tuning? Tuning = null, string Configuration = "",
    bool Transmitting = false, int Connection = 0)
{
    public Tuning? Listening => !Transmitting && Tuning is { IsSupported: true } ? Tuning : null;
}

internal sealed record StateChange(DateTimeOffset At, ReceiverState State);

internal sealed class ReceiverTimeline
{
    private readonly TimeSpan _timeout;
    private readonly List<StateChange> _changes;
    private DateTimeOffset? _lastSeen;

    public ReceiverTimeline(DateTimeOffset startedAt, TimeSpan timeout)
    {
        _timeout = timeout;
        _changes = [new StateChange(startedAt, new ReceiverState("Waiting for receiver"))];
    }

    public int Connection { get; private set; }
    public IReadOnlyList<StateChange> Changes => _changes;
    public HashSet<string> Versions { get; } = new(StringComparer.Ordinal);

    public void Observe(SessionEvent entry)
    {
        AdvanceTo(entry.At);
        if (entry.Closed)
        {
            Set(entry.At, new ReceiverState("Disconnected"));
            _lastSeen = null;
            return;
        }

        if (_lastSeen is null)
        {
            Connection++;
            Set(entry.At, new ReceiverState("Waiting for status", Connection: Connection));
        }
        _lastSeen = entry.At;

        if (entry.Status is { } status)
        {
            var description = status.Transmitting ? "Transmitting" : "Tuned, no transmit reported";
            Set(entry.At, new ReceiverState(description, Tuning.From(status), status.ConfigurationName,
                status.Transmitting, Connection));
        }
        if (entry.Heartbeat is { } heartbeat)
            Versions.Add((heartbeat.Version + " " + heartbeat.Revision).Trim());
    }

    public void AdvanceTo(DateTimeOffset at)
    {
        if (_lastSeen is not { } lastSeen || at < lastSeen + _timeout)
            return;
        Set(lastSeen + _timeout, new ReceiverState("Timed out"));
        _lastSeen = null;
    }

    public ReceiverState At(DateTimeOffset at)
    {
        var index = IndexAt(at);
        return index < 0 ? new ReceiverState("Before capture") : _changes[index].State;
    }

    public bool WasListening(Tuning tuning, DateTimeOffset from, DateTimeOffset until)
    {
        var index = IndexAt(from);
        if (index < 0 || _changes[index].State.Listening != tuning)
            return false;
        var configuration = _changes[index].State.Configuration;
        var connection = _changes[index].State.Connection;
        for (index++; index < _changes.Count && _changes[index].At < until; index++)
        {
            var state = _changes[index].State;
            if (state.Listening != tuning || state.Configuration != configuration || state.Connection != connection)
                return false;
        }
        return true;
    }

    private int IndexAt(DateTimeOffset at)
    {
        var low = 0;
        var high = _changes.Count;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (_changes[mid].At <= at)
                low = mid + 1;
            else
                high = mid;
        }
        return low - 1;
    }

    private void Set(DateTimeOffset at, ReceiverState state)
    {
        if (_changes[^1].State == state)
            return;
        if (_changes[^1].At == at)
            _changes[^1] = new StateChange(at, state);
        else
            _changes.Add(new StateChange(at, state));
    }
}
