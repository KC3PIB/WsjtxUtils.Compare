namespace WsjtxUtils.Compare.Common;

internal sealed record ReceptionDiagnostics(PassbandBin[] Passband, long Start, long BinMilliseconds,
    bool OneCyclePerBin, DiagnosticBin[] Time);
internal sealed record PassbandBin(int? From, int? Until, int Both, int OnlyA, int OnlyB, ChartStationDecode[] Examples);
internal readonly record struct DiagnosticBin(int ComparableCycles, int ActiveCycles, int Both, int OnlyA, int OnlyB,
    OffsetSummary Timing, OffsetSummary Frequency);
internal readonly record struct OffsetSummary(int Count, double Mean, double Min, double Max);

internal sealed class ReportDiagnostics
{
    private const int PassbandStep = 500;
    private const int PassbandLimit = 10_000;
    private const int ExamplesPerOutcome = 4;
    private const int DetailedBinLimit = 180;

    private readonly FrequencyBucket?[] _passband = new FrequencyBucket[PassbandLimit / PassbandStep + 2];
    private readonly long _start;
    private readonly long _width;
    private readonly bool _oneCyclePerBin;
    private readonly TimeBucket[] _time;
    private DateTimeOffset? _lastActive;

    public ReportDiagnostics(long start, long width, long ended, double period)
    {
        var periodMs = (long)(period * 1000);
        _oneCyclePerBin = periodMs > 0 && 86_400_000 % periodMs == 0 && (ended - start) / periodMs < DetailedBinLimit - 1;
        _width = _oneCyclePerBin ? periodMs : width;
        _start = start - (start % _width + _width) % _width;
        _time = new TimeBucket[(int)((ended - _start) / _width) + 1];
    }

    public void AddComparableTime(DateTimeOffset from, DateTimeOffset until, double period, CancellationToken token)
    {
        var step = TimeSpan.FromSeconds(period).Ticks;
        var lastStart = until.UtcTicks - step;
        var first = Radio.SlotAtOrAfter(from, period);
        while (first.UtcTicks <= lastStart)
        {
            token.ThrowIfCancellationRequested();
            var index = Index(first.ToUnixTimeMilliseconds());
            var nextBin = DateTimeOffset.UnixEpoch.UtcTicks + (_start + (index + 1) * _width) * TimeSpan.TicksPerMillisecond;
            var nextDay = first.UtcTicks - first.TimeOfDay.Ticks + TimeSpan.TicksPerDay;
            var exclusiveEnd = Math.Min(nextBin, nextDay);
            var last = Math.Min(lastStart, exclusiveEnd - 1);
            var count = (int)((last - first.UtcTicks) / step + 1);
            _time[index].ComparableCycles += count;
            if (last == lastStart)
                break;
            first = Radio.SlotAtOrAfter(new DateTimeOffset(exclusiveEnd, TimeSpan.Zero), period);
        }
    }

    public void Add(ReportRow row, bool measurePair)
    {
        var slot = row.First.Slot;
        ref var time = ref _time[Index(slot.ToUnixTimeMilliseconds())];
        if (_lastActive != slot)
        {
            _lastActive = slot;
            time.ActiveCycles++;
            // A custom period can cross midnight and round a decode into a valid
            // comparison slot that starts off the new UTC day's cycle grid.
            if (Radio.SlotAtOrAfter(slot, row.First.Tuning.Period) != slot)
                time.ComparableCycles++;
        }
        time.Counts.Add(row);
        if (row.Paired)
        {
            time.Timing.Add(row.TimingDifference);
            time.Frequency.Add(row.FrequencyDifference);
        }

        var offset = AudioOffset(row.First);
        if (row.Paired)
            offset = (offset + AudioOffset(row.Reception.B!)) / 2;
        var index = offset < 0 ? 0 : offset >= PassbandLimit ? _passband.Length - 1 : (int)(offset / PassbandStep) + 1;
        var bucket = _passband[index] ??= new FrequencyBucket();
        bucket.Add(row, measurePair);
    }

    public ReceptionDiagnostics Finish()
    {
        var first = Array.FindIndex(_passband, static bin => bin is not null);
        var last = Array.FindLastIndex(_passband, static bin => bin is not null);
        var passband = first < 0 ? [] : Enumerable.Range(first, last - first + 1).Select(index =>
        {
            var bin = _passband[index];
            return new PassbandBin(index == 0 ? null : (index - 1) * PassbandStep,
                index == _passband.Length - 1 ? null : index * PassbandStep,
                bin?.Counts.Both ?? 0, bin?.Counts.OnlyA ?? 0, bin?.Counts.OnlyB ?? 0, bin?.Examples.ToArray() ?? []);
        }).ToArray();
        return new ReceptionDiagnostics(passband, _start, _width, _oneCyclePerBin, _time.Select(static bin =>
            new DiagnosticBin(bin.ComparableCycles, bin.ActiveCycles, bin.Counts.Both, bin.Counts.OnlyA,
                bin.Counts.OnlyB, bin.Timing.Summarize(), bin.Frequency.Summarize())).ToArray());
    }

    private int Index(long time) => (int)Math.Clamp((time - _start) / _width, 0, _time.Length - 1);

    private static double AudioOffset(Observation observation) =>
        Radio.FrequencyDifference(observation.Tuning.DialHz, observation.FrequencyHz);

    private sealed class FrequencyBucket
    {
        public ReportCounts Counts;
        public List<ChartStationDecode> Examples { get; } = new(3 * ExamplesPerOutcome);

        public void Add(ReportRow row, bool measurePair)
        {
            Counts.Add(row);
            var count = row.Paired ? Counts.Both : row.A is not null ? Counts.OnlyA : Counts.OnlyB;
            if (count <= ExamplesPerOutcome)
                Examples.Add(ChartStationDecode.From(row, measurePair));
        }
    }

    private struct TimeBucket
    {
        public int ComparableCycles;
        public int ActiveCycles;
        public ReportCounts Counts;
        public Offsets Timing;
        public Offsets Frequency;
    }

    private struct Offsets
    {
        private int _count;
        private double _sum;
        private double _min;
        private double _max;

        public void Add(double value)
        {
            if (!double.IsFinite(value))
                return;
            _min = _count == 0 ? value : Math.Min(_min, value);
            _max = _count == 0 ? value : Math.Max(_max, value);
            _sum += value;
            _count++;
        }

        public readonly OffsetSummary Summarize() => _count == 0 ? default : new(_count, _sum / _count, _min, _max);
    }
}
