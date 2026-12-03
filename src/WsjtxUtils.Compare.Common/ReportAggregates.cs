namespace WsjtxUtils.Compare.Common;

internal sealed class ReportAggregates
{
    private readonly Dictionary<string, int> _stations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (bool Valid, (double Km, double? Bearing)? Path)> _paths =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _hasOrigin;
    private readonly bool _includeLowConfidence;
    private readonly (double Latitude, double Longitude) _origin;

    public ReportAggregates(SessionAnalysis analysis, CancellationToken token)
    {
        _hasOrigin = Maidenhead.TryGetCenter(analysis.StationGrid, out _origin);
        _includeLowConfidence = analysis.Header.Settings.IncludeLowConfidence;
        Charts = new ReportCharts(analysis, token);
    }

    public int Count { get; private set; }
    public int WithGrid { get; private set; }
    public int FlaggedOnAOnly { get; private set; }
    public int FlaggedOnBOnly { get; private set; }
    public SummaryAccumulator Total { get; } = new();
    public MeasurementAccumulator Measurements { get; } = new();
    public ReportCharts Charts { get; }
    public Dictionary<(string Band, string Mode), SummaryAccumulator> Bands { get; } = [];
    public Dictionary<(DateTimeOffset Hour, string Band, string Mode), SummaryAccumulator> Hours { get; } = [];
    public Dictionary<(string Band, string Mode, int Bin), SummaryAccumulator> Distances { get; } = [];
    public Dictionary<(string Band, string Mode, int Bin), SummaryAccumulator> Bearings { get; } = [];

    public (bool UsedForPairedSnr, (double Km, double? Bearing)? Path) Add(ReportRow row)
    {
        var a = StationId(row.A?.DECallsign);
        var b = StationId(row.B?.DECallsign);
        var band = Radio.Band(row.First.Tuning.DialHz);
        var mode = row.First.Tuning.Mode;
        var flagged = row.FlaggedPair;
        var measurePair = row.Reception.UsesPairedSnr(_includeLowConfidence);
        if (flagged)
        {
            if (!row.A!.Source.LowConfidence)
                FlaggedOnBOnly++;
            else if (!row.B!.Source.LowConfidence)
                FlaggedOnAOnly++;
        }
        Count++;
        Total.Add(row, a, b, measurePair: false);
        Measurements.Add(row, measurePair);
        AddSummary(Bands, (band, mode), row, a, b, measurePair);
        AddSummary(Hours, (Hour(row.First.Slot), band, mode), row, a, b, measurePair);

        var grid = row.Grid;
        (bool Valid, (double Km, double? Bearing)? Path) location = default;
        if (grid.Length != 0 && !_paths.TryGetValue(grid, out location) && Maidenhead.TryGetCenter(grid, out var center))
        {
            location = (true, _hasOrigin ? Maidenhead.Path(_origin, center) : null);
            _paths.Add(grid, location);
        }
        if (location.Valid)
            WithGrid++;
        if (location.Path is { } path)
        {
            AddSummary(Distances, (band, mode, DistanceBin(path.Km)), row, a, b, measurePair);
            if (path.Bearing is { } bearing)
                AddSummary(Bearings, (band, mode, BearingBin(bearing)), row, a, b, measurePair);
        }
        Charts.Add(row, location.Path, measurePair);
        return (measurePair, location.Path);
    }

    public static int DistanceBin(double km) => km switch { < 500 => 0, < 1500 => 1, < 3000 => 2, < 6000 => 3, _ => 4 };
    public static int BearingBin(double bearing) => (int)((bearing + 22.5) / 45) % 8;

    public static DateTimeOffset Hour(DateTimeOffset at) =>
        new(at.Year, at.Month, at.Day, at.Hour, 0, 0, TimeSpan.Zero);

    private int StationId(string? station)
    {
        if (string.IsNullOrEmpty(station))
            return 0;
        if (!_stations.TryGetValue(station, out var id))
            _stations.Add(station, id = _stations.Count + 1);
        return id;
    }

    private static void AddSummary<TKey>(Dictionary<TKey, SummaryAccumulator> groups, TKey key,
        ReportRow row, int a, int b, bool measurePair) where TKey : notnull
    {
        if (!groups.TryGetValue(key, out var summary))
            groups.Add(key, summary = new SummaryAccumulator());
        summary.Add(row, a, b, measurePair);
    }
}
