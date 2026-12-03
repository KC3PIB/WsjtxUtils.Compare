using WsjtxUtils.Compare.Common.Settings;

namespace WsjtxUtils.Compare.Common;

public sealed class ReportOptions
{
    public int? SignalFrequencyToleranceHz { get; set; }
    public double? PairingWindowSeconds { get; set; }
    public double? DecodeTimeToleranceSeconds { get; set; }
    public bool? IncludeLowConfidence { get; set; }
    public string? StationGrid { get; set; }
    public string? ComparisonNotes { get; set; }

    internal void ApplyTo(CompareSettings settings)
    {
        settings.SignalFrequencyToleranceHz = SignalFrequencyToleranceHz ?? settings.SignalFrequencyToleranceHz;
        settings.AmountOfSecondsInBufferWithNoMatchIsUncorrelated =
            PairingWindowSeconds ?? settings.AmountOfSecondsInBufferWithNoMatchIsUncorrelated;
        settings.IsCorrelatedDecodeWiggleTimeInSeconds =
            DecodeTimeToleranceSeconds ?? settings.IsCorrelatedDecodeWiggleTimeInSeconds;
        settings.IncludeLowConfidence = IncludeLowConfidence ?? settings.IncludeLowConfidence;
        settings.StationGrid = StationGrid ?? settings.StationGrid;
        settings.ComparisonNotes = ComparisonNotes ?? settings.ComparisonNotes;
    }
}
