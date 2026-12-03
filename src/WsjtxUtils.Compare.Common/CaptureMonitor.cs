using WsjtxUtils.Compare.Common.Settings;
using WsjtxUtils.WsjtxMessages.Messages;

namespace WsjtxUtils.Compare.Common;

internal readonly record struct ReceiverActivity(string Name, DateTimeOffset? LastPacket, Tuning? Tuning,
    bool Transmitting, bool Connected, bool Closed, bool Quiet, long Decodes, long Conflicts, int[] RecentDecodes);

internal readonly record struct CaptureSnapshot(DateTimeOffset? Started, DateTimeOffset? Ended, string? Directory, string? Endpoint,
    bool Reporting, ReceiverActivity A, ReceiverActivity B, DateTimeOffset? FirstFullSlotStart,
    TimeSpan ComparableTime, int Gaps, DateTimeOffset? LastJournalWrite, DateTimeOffset? ScheduledStop,
    CaptureTransportStats Transport);

internal sealed class CaptureMonitor(CompareSettings settings)
{
    public const int BucketSeconds = 5;
    public const int BucketCount = 60;
    private readonly object _gate = new();
    private readonly Receiver _a = new(settings.ReceiverA.DisplayName);
    private readonly Receiver _b = new(settings.ReceiverB.DisplayName);
    private readonly TimeSpan _timeout = TimeSpan.FromSeconds(settings.ReceiverTimeoutSeconds);
    private DateTimeOffset? _started;
    private string? _directory;
    private string? _endpoint;
    private DateTimeOffset? _ended;
    private DateTimeOffset? _scheduledStop;
    private DateTimeOffset? _lastJournalWrite;
    private DateTimeOffset? _accountedThrough;
    private TimeSpan _comparableTime;
    private int _gaps;
    private bool _comparing;

    public CaptureDiagnostics Diagnostics { get; } = new();

    public bool IsReporting
    {
        get
        {
            lock (_gate)
                return _ended.HasValue;
        }
    }

    public void BeginCapture(DateTimeOffset started, string directory, string endpoint,
        DateTimeOffset? scheduledStop = null, DateTimeOffset? writtenAt = null)
    {
        lock (_gate)
        {
            _started = started;
            _directory = directory;
            _endpoint = endpoint;
            _accountedThrough = started;
            _scheduledStop = scheduledStop;
            _lastJournalWrite = writtenAt ?? started;
        }
    }

    public void BeginReport(DateTimeOffset ended, DateTimeOffset? writtenAt = null)
    {
        lock (_gate)
        {
            (_comparableTime, _gaps) = ProjectHealth(ended);
            _comparing = false;
            _ended = ended;
            _lastJournalWrite = writtenAt ?? ended;
        }
    }

    public void Observe(SessionEvent entry, DateTimeOffset? writtenAt = null)
    {
        lock (_gate)
        {
            _lastJournalWrite = writtenAt ?? entry.At;
            var receiver = entry.Id == settings.ReceiverA.Id ? _a : _b;
            if (entry.ConflictingEndpoint)
            {
                receiver.Conflicts++;
                return;
            }
            var wasComparing = _comparing && ComparableUntil() > entry.At;
            (_comparableTime, _gaps) = ProjectHealth(entry.At);
            _accountedThrough = entry.At;

            if (receiver.LastPacket is not { } last || entry.At - last >= _timeout)
                receiver.ResetStatus();

            receiver.LastPacket = entry.At;
            receiver.Connected = !entry.Closed;
            if (entry.Closed)
                receiver.ResetStatus();
            else if (entry.Status is { } status)
                receiver.UpdateStatus(entry.At, status);
            var liveDecode = entry.Decode is { New: true, OffAir: false };
            var liveWspr = entry.Wspr is { New: true, OffAir: false };
            if (liveDecode || liveWspr)
            {
                receiver.LastLiveDecode = entry.At;
                if (entry.Decode is not { LowConfidence: true } || settings.IncludeLowConfidence)
                    receiver.Count(Bucket(entry.At));
            }

            _comparing = ComparableUntil() > entry.At;
            if (wasComparing && !_comparing)
                _gaps++;
        }
    }

    public CaptureSnapshot Snapshot(DateTimeOffset now)
    {
        lock (_gate)
        {
            now = _ended ?? now;
            var bucket = Bucket(now);
            var a = _a.Snapshot(bucket, now, _timeout);
            var b = _b.Snapshot(bucket, now, _timeout);
            var (comparableTime, gaps) = ProjectHealth(now);
            return new CaptureSnapshot(_started, _ended, _directory, _endpoint, _ended.HasValue,
                a, b, FirstFullSlotStart(a, b), comparableTime, gaps, _lastJournalWrite, _scheduledStop, Diagnostics.Snapshot());
        }
    }

    private DateTimeOffset? ComparableUntil()
    {
        if (_a.Listening is not { } tuning || tuning != _b.Listening ||
            _a.LastPacket is not { } a || _b.LastPacket is not { } b)
            return null;
        return (a < b ? a : b) + _timeout;
    }

    private (TimeSpan ComparableTime, int Gaps) ProjectHealth(DateTimeOffset at)
    {
        // Snapshots project from the last processed event without advancing it past queued packets.
        if (!_comparing || _accountedThrough is not { } from || ComparableUntil() is not { } until || at <= from)
            return (_comparableTime, _gaps);
        var end = at < until ? at : until;
        return (_comparableTime + (end - from), _gaps + (at >= until ? 1 : 0));
    }

    private DateTimeOffset? FirstFullSlotStart(ReceiverActivity a, ReceiverActivity b)
    {
        if (_started is not { } started || _ended.HasValue || a.Transmitting || b.Transmitting ||
            a.Tuning is not { IsSupported: true } tuning || tuning != b.Tuning)
            return null;

        var stableFrom = _a.StatusSince > _b.StatusSince ? _a.StatusSince : _b.StatusSince;
        return Radio.SlotAtOrAfter(stableFrom > started ? stableFrom : started, tuning.Period);
    }

    private static long Bucket(DateTimeOffset at) => at.UtcTicks / TimeSpan.TicksPerSecond / BucketSeconds;

    private sealed class Receiver(string name)
    {
        private readonly (long Bucket, int Count)[] _recent = new (long, int)[BucketCount];
        public DateTimeOffset? LastPacket { get; set; }
        public DateTimeOffset? LastLiveDecode { get; set; }
        private Tuning? Tuning { get; set; }
        private bool Transmitting { get; set; }
        public Tuning? Listening => Connected && !Transmitting && Tuning is { IsSupported: true } ? Tuning : null;
        private string? Configuration { get; set; }
        public DateTimeOffset StatusSince { get; private set; }
        public bool Connected { get; set; }
        public long Decodes { get; private set; }
        public long Conflicts { get; set; }

        public void ResetStatus()
        {
            Tuning = null;
            Transmitting = false;
            Configuration = null;
            LastLiveDecode = null;
        }

        public void UpdateStatus(DateTimeOffset at, Status status)
        {
            var tuning = Tuning.From(status);
            if (tuning == Tuning && Transmitting == status.Transmitting && Configuration == status.ConfigurationName)
                return;

            Tuning = tuning;
            Transmitting = status.Transmitting;
            Configuration = status.ConfigurationName;
            StatusSince = at;
        }

        public void Count(long bucket)
        {
            var index = (int)(bucket % BucketCount);
            ref var slot = ref _recent[index];
            slot = (bucket, slot.Bucket == bucket ? slot.Count + 1 : 1);
            Decodes++;
        }

        public ReceiverActivity Snapshot(long bucket, DateTimeOffset now, TimeSpan timeout)
        {
            var recent = new int[BucketCount];
            for (var i = 0; i < recent.Length; i++)
            {
                var at = bucket - recent.Length + 1 + i;
                if (at < 0)
                    continue;
                var slot = _recent[at % BucketCount];
                if (slot.Bucket == at)
                    recent[i] = slot.Count;
            }
            var connected = Connected && LastPacket is { } last && now - last < timeout;
            var quietSince = LastLiveDecode is { } decode && decode > StatusSince ? decode : StatusSince;
            var quiet = connected && Listening is { } tuning &&
                (now - quietSince).TotalSeconds >= Math.Max(60, tuning.Period * 3);
            return new ReceiverActivity(name, LastPacket, connected ? Tuning : null, connected && Transmitting,
                connected, !Connected && LastPacket.HasValue, quiet, Decodes, Conflicts, recent);
        }
    }
}
