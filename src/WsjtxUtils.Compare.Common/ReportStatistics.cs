namespace WsjtxUtils.Compare.Common;

internal readonly record struct ReportSummary(int Both, int OnlyA, int OnlyB, int FlaggedPairs, int StationCount, int AStations,
    int BStations, double? Median);

internal readonly record struct SignalMeasurement(int Count, double Median, double Lower, double Upper);

internal sealed record ReportMeasurements(SignalMeasurement PairedSnr, SignalMeasurement OnlyASnr,
    SignalMeasurement OnlyBSnr, SignalMeasurement Timing, SignalMeasurement Frequency,
    IReadOnlyList<(double From, int Count)> PairedBins, IReadOnlyList<(double From, int Count)> OnlyABins,
    IReadOnlyList<(double From, int Count)> OnlyBBins);

internal sealed class SummaryAccumulator
{
    private readonly HashSet<int> _a = [];
    private readonly HashSet<int> _b = [];
    private ReportCounts _counts;
    private SignalHistogram? _deltas;

    public void Add(ReportRow row, int a, int b, bool measurePair)
    {
        if (a != 0)
            _a.Add(a);
        if (b != 0)
            _b.Add(b);
        _counts.Add(row);
        if (measurePair)
            (_deltas ??= new()).Add(row.SnrDifference);
    }

    public ReportSummary Summarize()
    {
        var stations = _a.Count + _b.Count;
        foreach (var station in _b)
        {
            if (_a.Contains(station))
                stations--;
        }
        return new ReportSummary(_counts.Both, _counts.OnlyA, _counts.OnlyB, _counts.FlaggedPairs, stations, _a.Count, _b.Count,
            _deltas?.Measure().Median);
    }
}

internal struct ReportCounts
{
    public int Both { get; private set; }
    public int OnlyA { get; private set; }
    public int OnlyB { get; private set; }
    public int FlaggedPairs { get; private set; }

    public void Add(ReportRow row) => Add(row.Reception);

    public void Add(Reception reception)
    {
        if (reception.Paired)
        {
            Both++;
            if (reception.FlaggedPair)
                FlaggedPairs++;
        }
        else if (reception.A is not null)
            OnlyA++;
        else
            OnlyB++;
    }
}

internal sealed class MeasurementAccumulator
{
    public const int PairedBinWidth = 2;
    public const int ExclusiveBinWidth = 5;

    private readonly SignalHistogram _paired = new();
    private readonly SignalHistogram _onlyA = new();
    private readonly SignalHistogram _onlyB = new();
    private readonly List<double> _timing = [];
    private readonly List<double> _frequency = [];

    public void Add(ReportRow row, bool measurePair)
    {
        if (row.Paired)
        {
            if (measurePair)
                _paired.Add(row.SnrDifference);
            var offset = row.TimingDifference;
            if (double.IsFinite(offset))
                _timing.Add(offset);
            _frequency.Add(row.FrequencyDifference);
        }
        else if (row.A is not null)
            _onlyA.Add(row.A.Source.Snr);
        else
            _onlyB.Add(row.B!.Source.Snr);
    }

    public ReportMeasurements Summarize() =>
        new(_paired.Measure(), _onlyA.Measure(), _onlyB.Measure(), Measure(_timing), Measure(_frequency),
            _paired.Bins(PairedBinWidth), _onlyA.Bins(ExclusiveBinWidth), _onlyB.Bins(ExclusiveBinWidth));

    private static SignalMeasurement Measure(List<double> values)
    {
        if (values.Count == 0)
            return default;
        values.Sort();
        return new SignalMeasurement(values.Count, Percentile(0.5), Percentile(0.1), Percentile(0.9));

        double Percentile(double fraction)
        {
            var position = (values.Count - 1) * fraction;
            var left = (int)position;
            var right = (int)Math.Ceiling(position);
            return values[left] + (values[right] - values[left]) * (position - left);
        }
    }
}

// SNR is integral in the WSJT-X protocol. Keep counts by value so exact percentiles
// need storage proportional to distinct values, even for multi-day sessions.
internal sealed class SignalHistogram
{
    private readonly Dictionary<double, int> _frequencies = [];
    private int _count;

    public void Add(double value, int count = 1)
    {
        _frequencies[value] = _frequencies.GetValueOrDefault(value) + count;
        _count += count;
    }

    public SignalMeasurement Measure()
    {
        if (_count == 0)
            return default;
        var sorted = _frequencies.OrderBy(pair => pair.Key).ToArray();
        return new SignalMeasurement(_count, Percentile(0.5), Percentile(0.1), Percentile(0.9));

        double Percentile(double fraction)
        {
            var position = (_count - 1) * fraction;
            var left = (int)position;
            var right = (int)Math.Ceiling(position);
            var seen = 0;
            var lower = sorted[0].Key;
            var foundLower = false;
            foreach (var (value, count) in sorted)
            {
                seen += count;
                if (!foundLower && seen > left)
                {
                    lower = value;
                    foundLower = true;
                }
                if (seen > right)
                    return lower + (value - lower) * (position - left);
            }
            throw new InvalidOperationException("Histogram count is inconsistent.");
        }
    }

    // The chart payload uses alternating integral SNR differences and counts.
    public long[] IntegralCounts()
    {
        var counts = new long[_frequencies.Count * 2];
        var index = 0;
        foreach (var (value, count) in _frequencies)
        {
            counts[index++] = (long)value;
            counts[index++] = count;
        }
        return counts;
    }

    public IReadOnlyList<(double From, int Count)> Bins(int width)
    {
        var bins = new SortedDictionary<double, int>();
        foreach (var (value, count) in _frequencies)
        {
            var start = Math.Floor(value / width) * width;
            bins[start] = bins.GetValueOrDefault(start) + count;
        }
        return bins.Select(pair => (pair.Key, pair.Value)).ToArray();
    }
}
