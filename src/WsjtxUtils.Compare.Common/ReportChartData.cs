using System.Globalization;

namespace WsjtxUtils.Compare.Common;

internal sealed record ReportChartData(long Start, long BinMilliseconds, bool HasStationGrid,
    ChartReceiverInterval[] ReceiverIntervals, ChartSeries[] Series);
internal sealed record ChartSeries(string Band, string Mode, ChartBin[] Time, SignalCell[] Signals,
    PathCell[] Paths, PathSummary[] Bearings, PathSummary[] Distances, int Located, int Total,
    double? MedianDelta, double SignalBinDb, PairOutcomes Outcomes, DeltaBin[] Deltas, PowerSummary[] Powers, ChartStation[] Stations,
    ReceptionDiagnostics Diagnostics);
internal sealed record ChartStation(string Callsign, int Both, int OnlyA, int OnlyB, int SnrPairs, double? Median,
    ChartStationDecode[] Decodes, ChartStationBin[] Time, ChartStationDecode[] LaterExamples);
internal sealed record ChartStationBin(int Index, int Both, int OnlyA, int OnlyB, long[] DeltaCounts, int BearingMask, int DistanceMask);
internal readonly record struct ChartStationDecode(long Slot, string Message, int? SnrA, int? SnrB,
    bool LowA, bool LowB, bool Measured)
{
    public static ChartStationDecode From(ReportRow row, bool measured) =>
        new(row.First.Slot.ToUnixTimeMilliseconds(), row.First.Source.Message,
            row.A?.Source.Snr, row.B?.Source.Snr, row.A?.Source.LowConfidence == true,
            row.B?.Source.LowConfidence == true, measured);
}
internal sealed record PairOutcomes(int AHigher, int Equal, int BHigher);
internal sealed record DeltaBin(int? From, int? To, int Count);
internal sealed record ChartReceiverInterval(double From, double Until, ChartReceiverState A, ChartReceiverState B,
    bool Comparable, string Reason);
internal sealed record ChartReceiverState(string Status, string Label, string? Band, string? Mode);
internal sealed record ChartBin(int Both, int OnlyA, int OnlyB, int FlaggedPairs, long ComparableTicks, double? Median,
    long[] DeltaCounts);
internal sealed record SignalCell(double A, double B, int Count);
internal sealed record PathCell(double Km, double Bearing, int Both, int OnlyA, int OnlyB, int FlaggedPairs);
internal sealed record PowerSummary(int Dbm, PathSummary Stats);
internal sealed record PathSummary(int Both, int OnlyA, int OnlyB, int FlaggedPairs, SignalMeasurement Measurement);

internal sealed class ReportCharts
{
    private static readonly long[] BinSizes = [15_000, 60_000, 300_000, 900_000, 1_800_000, 3_600_000,
        7_200_000, 14_400_000, 43_200_000, 86_400_000];

    private readonly long _start;
    private readonly long _startTicks;
    private readonly long _width;
    private readonly int _bins;
    private readonly long _ended;
    private readonly Dictionary<(string Band, string Mode), double> _periods = [];
    private readonly bool _hasStationGrid;
    private readonly IReadOnlyList<ReceiverInterval> _receiverIntervals;
    private readonly Dictionary<(string Band, string Mode), Series> _series = [];

    public ReportCharts(SessionAnalysis analysis, CancellationToken token)
    {
        _hasStationGrid = analysis.StationGrid.Length > 0;
        _receiverIntervals = analysis.ReceiverIntervals;
        var started = analysis.Header.StartedAt.ToUnixTimeMilliseconds();
        _ended = analysis.EndedAt.ToUnixTimeMilliseconds();
        var duration = _ended - started;
        var width = BinSizes.FirstOrDefault(size => duration <= size * 71);
        if (width == 0)
            width = (long)Math.Ceiling(duration / (71.0 * BinSizes[^1])) * BinSizes[^1];
        _width = width;
        _start = started - (started % width + width) % width;
        _startTicks = DateTimeOffset.UnixEpoch.UtcTicks + _start * TimeSpan.TicksPerMillisecond;
        var binTicks = _width * TimeSpan.TicksPerMillisecond;
        _bins = (int)((_ended - _start) / width) + 1;
        foreach (var interval in analysis.Listening)
        {
            token.ThrowIfCancellationRequested();
            var key = Key(interval.Tuning);
            var period = interval.Tuning.Period;
            if (_periods.TryGetValue(key, out var existing) && existing != period)
                period = 0;
            _periods[key] = period;
        }

        AddComparableCycles(token);

        foreach (var interval in analysis.Listening)
        {
            token.ThrowIfCancellationRequested();
            var target = GetSeries(interval.Tuning);
            var from = interval.From.UtcTicks - _startTicks;
            var until = interval.Until.UtcTicks - _startTicks;
            while (from < until)
            {
                var index = (int)(from / binTicks);
                var end = Math.Min(until, (index + 1) * binTicks);
                target.CoverageTicks[index] += end - from;
                from = end;
            }
        }
    }

    private void AddComparableCycles(CancellationToken token)
    {
        // Status intervals can break at either receiver's state change. Extend across changes
        // that leave both receivers on the same tuning, configuration, and connection.
        for (var i = 0; i < _receiverIntervals.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var interval = _receiverIntervals[i];
            if (interval.ComparableTuning is not { } tuning)
                continue;
            var until = interval.Until;
            while (i + 1 < _receiverIntervals.Count)
            {
                var next = _receiverIntervals[i + 1];
                if (!StableListening(interval.A, next.A) || !StableListening(interval.B, next.B))
                    break;
                token.ThrowIfCancellationRequested();
                until = next.Until;
                i++;
            }
            GetSeries(tuning).Diagnostics.AddComparableTime(interval.From, until, tuning.Period, token);
        }
    }

    private static bool StableListening(ReceiverState a, ReceiverState b) =>
        a.Listening == b.Listening && a.Configuration == b.Configuration && a.Connection == b.Connection;

    public void Add(ReportRow row, (double Km, double? Bearing)? path, bool measurePair)
    {
        var target = GetSeries(row.First.Tuning);
        var time = Index(row.First.Slot.ToUnixTimeMilliseconds());
        target.Time[time].Add(row, measurePair);
        target.Diagnostics.Add(row, measurePair);
        target.Total++;
        var distance = path is { } known ? ReportAggregates.DistanceBin(known.Km) : -1;
        var direction = path?.Bearing is { } azimuth ? ReportAggregates.BearingBin(azimuth) : -1;
        target.AddStation(time, row, measurePair, direction, distance);
        if (measurePair)
        {
            var signal = (row.A!.Source.Snr, row.B!.Source.Snr);
            target.Signals[signal] = target.Signals.GetValueOrDefault(signal) + 1;
        }
        if (row.First.Wspr is { } beacon)
        {
            target.Powers.TryGetValue(beacon.Power, out var power);
            power.Add(row, measurePair);
            target.Powers[beacon.Power] = power;
        }
        if (path is not { } location)
            return;

        target.Located++;
        target.Distances[distance].Add(row, measurePair);
        if (location.Bearing is not { } bearing)
        {
            // A coincident grid has a known distance but no meaningful bearing.
            if (location.Km < 0.001)
            {
                target.Paths.TryGetValue((-1, 0), out var atOrigin);
                atOrigin.Add(row, measurePair: false);
                target.Paths[(-1, 0)] = atOrigin;
            }
            return;
        }
        target.Bearings[direction].Add(row, measurePair);
        var pathBin = ((int)(bearing / 10), (int)(location.Km / 500));
        target.Paths.TryGetValue(pathBin, out var cell);
        cell.Add(row, measurePair: false);
        target.Paths[pathBin] = cell;
    }

    public ReportChartData Finish(CancellationToken token) =>
        new(_start, _width, _hasStationGrid, BuildReceiverIntervals(token), _series.OrderBy(k => k.Key.Band, StringComparer.Ordinal)
            .ThenBy(k => k.Key.Mode, StringComparer.Ordinal).Select(k => k.Value.Finish(k.Key, token)).ToArray());

    private ChartReceiverInterval[] BuildReceiverIntervals(CancellationToken token)
    {
        var intervals = new ChartReceiverInterval[_receiverIntervals.Count];
        for (var i = 0; i < intervals.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var interval = _receiverIntervals[i];
            var a = DescribeReceiver(interval.A);
            var b = DescribeReceiver(interval.B);
            var comparable = interval.ComparableTuning is not null;
            var reason = comparable ? "Both receivers reported matching tuning"
                : a.Status != "tuned" || b.Status != "tuned" ? UnavailableReason(a, b)
                : interval.A.Tuning!.DialHz != interval.B.Tuning!.DialHz ? "Dial frequencies differ"
                : interval.A.Tuning.Mode != interval.B.Tuning.Mode ? "Modes differ"
                : "Submode, period, or fast-mode settings differ";
            // Offsets preserve millisecond precision without sending very large absolute tick values.
            intervals[i] = new ChartReceiverInterval(
                (interval.From.UtcTicks - _startTicks) / (double)TimeSpan.TicksPerMillisecond,
                (interval.Until.UtcTicks - _startTicks) / (double)TimeSpan.TicksPerMillisecond,
                a, b, comparable, reason);
        }
        return intervals;
    }

    private static string UnavailableReason(ChartReceiverState a, ChartReceiverState b)
    {
        if (a.Status == "tuned")
            return "B " + b.Label;
        if (b.Status == "tuned")
            return "A " + a.Label;
        return "A " + a.Label + " · B " + b.Label;
    }

    private static ChartReceiverState DescribeReceiver(ReceiverState state)
    {
        if (state.Tuning is not { } tuning)
            return new ChartReceiverState("unavailable", state.Description.ToLowerInvariant(), null, null);

        var band = Radio.Band(tuning.DialHz);
        var status = state.Transmitting ? "transmitting" : tuning.IsSupported ? "tuned" : "unsupported";
        var hz = tuning.DialHz.ToString("N0", CultureInfo.InvariantCulture);
        var label = $"{state.Description} · {band} {tuning.Mode} · {hz} Hz";
        if (!tuning.IsSupported)
            label = "Unsupported tuning · " + label;
        if (tuning.SubMode.Length > 0)
            label += $" · {tuning.SubMode}";
        if (tuning.Period > 0)
            label += FormattableString.Invariant($" · {tuning.Period:g} s");
        if (tuning.FastMode)
            label += " · fast mode";
        if (state.Configuration.Length > 0)
            label += $" · {state.Configuration}";
        return new ChartReceiverState(status, label, band, tuning.Mode);
    }

    private int Index(long time) => (int)Math.Clamp((time - _start) / _width, 0, _bins - 1);

    private static (string Band, string Mode) Key(Tuning tuning) => (Radio.Band(tuning.DialHz), tuning.Mode);

    private Series GetSeries(Tuning tuning)
    {
        var key = Key(tuning);
        if (!_series.TryGetValue(key, out var target))
            _series.Add(key, target = new Series(_bins, new ReportDiagnostics(_start, _width, _ended, _periods.GetValueOrDefault(key))));
        return target;
    }

    private sealed class Series(int bins, ReportDiagnostics diagnostics)
    {
        private readonly Dictionary<string, StationBucket> _stations = new(StringComparer.OrdinalIgnoreCase);

        public ReportDiagnostics Diagnostics { get; } = diagnostics;
        public Bucket[] Time { get; } = new Bucket[bins];
        public long[] CoverageTicks { get; } = new long[bins];
        public Bucket[] Bearings { get; } = new Bucket[8];
        public Bucket[] Distances { get; } = new Bucket[5];
        public Dictionary<(int A, int B), int> Signals { get; } = [];
        public Dictionary<(int Bearing, int Distance), Bucket> Paths { get; } = [];
        public Dictionary<int, Bucket> Powers { get; } = [];
        public int Located { get; set; }
        public int Total { get; set; }

        public void AddStation(int time, ReportRow row, bool measurePair, int direction, int distance)
        {
            var call = row.A?.DECallsign;
            if (string.IsNullOrEmpty(call))
                call = row.B?.DECallsign ?? "";
            if (!_stations.TryGetValue(call, out var station))
                _stations.Add(call, station = new StationBucket());
            station.Add(time, row, measurePair, direction, distance);
        }

        private ChartStation[] FinishStations(CancellationToken token)
        {
            var stations = new ChartStation[_stations.Count];
            var index = 0;
            foreach (var (call, station) in _stations)
            {
                token.ThrowIfCancellationRequested();
                stations[index++] = station.Finish(call);
            }
            return stations;
        }

        public ChartSeries Finish((string Band, string Mode) key, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var (signals, step) = SignalDensity();
            var (median, outcomes, deltas) = DeltaProfile();
            return new ChartSeries(key.Band, key.Mode, Time.Select((b, i) =>
                new ChartBin(b.Both, b.OnlyA, b.OnlyB, b.FlaggedPairs, CoverageTicks[i], b.Summary().Measurement is { Count: > 0 } m
                    ? m.Median : null, b.DeltaCounts())).ToArray(),
                signals, Paths.Select(p => new PathCell(p.Key.Bearing < 0 ? 0 : p.Key.Distance * 500 + 250,
                    p.Key.Bearing * 10 + 5, p.Value.Both, p.Value.OnlyA, p.Value.OnlyB, p.Value.FlaggedPairs)).ToArray(),
                Bearings.Select(b => b.Summary()).ToArray(), Distances.Select(b => b.Summary()).ToArray(), Located, Total, median, step, outcomes, deltas,
                Powers.OrderBy(p => p.Key).Select(p => new PowerSummary(p.Key, p.Value.Summary())).ToArray(),
                FinishStations(token), Diagnostics.Finish());
        }

        private (SignalCell[] Cells, double Step) SignalDensity()
        {
            if (Signals.Count == 0)
                return ([], 1);
            var min = Signals.Keys.Min(s => Math.Min(s.A, s.B));
            var max = Signals.Keys.Max(s => Math.Max(s.A, s.B));
            var step = Math.Max(1, Math.Ceiling(((double)max - min) / 64));
            // A common grid keeps the 1:1 line meaningful and bounds the serialized density data.
            var cells = Signals.GroupBy(s => (A: min + Math.Floor((s.Key.A - (double)min) / step) * step,
                B: min + Math.Floor((s.Key.B - (double)min) / step) * step))
                .Select(g => new SignalCell(g.Key.A, g.Key.B, g.Sum(s => s.Value))).ToArray();
            return (cells, step);
        }

        private (double? Median, PairOutcomes Outcomes, DeltaBin[] Bins) DeltaProfile()
        {
            if (Signals.Count == 0)
                return (null, new PairOutcomes(0, 0, 0), []);

            const int limit = 12;
            var deltas = new SignalHistogram();
            var positive = 0;
            var negative = 0;
            var counts = new int[2 * limit + 3];
            var radius = 2;
            foreach (var (pair, count) in Signals)
            {
                var delta = (double)pair.B - pair.A;
                deltas.Add(delta, count);
                if (delta < 0)
                    negative += count;
                else if (delta > 0)
                    positive += count;
                var bin = (int)Math.Clamp(delta, -limit - 1, limit + 1);
                radius = Math.Max(radius, Math.Abs(bin));
                counts[bin + limit + 1] += count;
            }

            var bins = new DeltaBin[2 * radius + 1];
            for (var offset = -radius; offset <= radius; offset++)
                bins[offset + radius] = new DeltaBin(offset < -limit ? null : offset,
                    offset > limit ? null : offset, counts[offset + limit + 1]);
            return (deltas.Measure().Median, new PairOutcomes(negative, counts[limit + 1], positive), bins);
        }
    }

    private sealed class StationBucket
    {
        // Keep the full summary, plus an early sample of each outcome for offline inspection.
        private const int DecodeLimitPerOutcome = 12;

        private readonly Dictionary<int, StationTime> _time = [];
        private Bucket _summary;
        private List<ChartStationDecode>? _laterExamples;
        private List<ChartStationDecode>? _shared;
        private List<ChartStationDecode>? _onlyA;
        private List<ChartStationDecode>? _onlyB;

        public void Add(int index, ReportRow row, bool measurePair, int direction, int distance)
        {
            _summary.Add(row, measurePair);
            var time = _time.GetValueOrDefault(index);
            time.Totals.Add(row, measurePair);
            if (direction >= 0)
                time.BearingMask |= 1 << direction;
            if (distance >= 0)
                time.DistanceMask |= 1 << distance;

            var decodes = row.Paired ? _shared ??= [] : row.A is not null ? _onlyA ??= [] : _onlyB ??= [];
            var firstOfOutcome = row.Paired ? time.Totals.Both == 1
                : row.A is not null ? time.Totals.OnlyA == 1 : time.Totals.OnlyB == 1;
            // The regular preview already covers early bins. Reserve a single example per outcome
            // in later bins so a selected range can still show an actual decode.
            if (decodes.Count < DecodeLimitPerOutcome)
                decodes.Add(ChartStationDecode.From(row, measurePair));
            else if (firstOfOutcome)
                (_laterExamples ??= []).Add(ChartStationDecode.From(row, measurePair));
            _time[index] = time;
        }

        public ChartStation Finish(string callsign)
        {
            var result = _summary.Summary();
            var measurement = result.Measurement;
            ChartStationDecode[] decodes = [.. _shared ?? [], .. _onlyA ?? [], .. _onlyB ?? []];
            Array.Sort(decodes, static (a, b) => a.Slot.CompareTo(b.Slot));
            return new ChartStation(callsign, result.Both, result.OnlyA, result.OnlyB,
                measurement.Count, measurement.Count > 0 ? measurement.Median : null, decodes,
                _time.Select(pair => new ChartStationBin(pair.Key, pair.Value.Totals.Both, pair.Value.Totals.OnlyA,
                    pair.Value.Totals.OnlyB, pair.Value.Totals.DeltaCounts(), pair.Value.BearingMask, pair.Value.DistanceMask)).ToArray(),
                _laterExamples?.ToArray() ?? []);
        }
    }

    private struct StationTime
    {
        public Bucket Totals;
        public int BearingMask;
        public int DistanceMask;
    }

    private struct Bucket
    {
        private ReportCounts _counts;
        private SignalHistogram? _deltas;
        public readonly int Both => _counts.Both;
        public readonly int OnlyA => _counts.OnlyA;
        public readonly int OnlyB => _counts.OnlyB;

        public readonly int FlaggedPairs => _counts.FlaggedPairs;

        public void Add(ReportRow row, bool measurePair)
        {
            _counts.Add(row);
            if (measurePair)
                (_deltas ??= new()).Add(row.SnrDifference);
        }

        public readonly long[] DeltaCounts() => _deltas?.IntegralCounts() ?? [];

        public readonly PathSummary Summary() =>
            new(Both, OnlyA, OnlyB, FlaggedPairs, _deltas?.Measure() ?? default);
    }
}
