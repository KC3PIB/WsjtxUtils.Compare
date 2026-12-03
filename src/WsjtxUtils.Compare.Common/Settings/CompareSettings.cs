using System.Net;

namespace WsjtxUtils.Compare.Common.Settings;

public sealed class CompareSettings
{
    public ServerSettings Server { get; set; } = new();
    public ReceiverSettings ReceiverA { get; set; } = new() { Id = "A" };
    public ReceiverSettings ReceiverB { get; set; } = new() { Id = "B" };
    public string SessionLabel { get; set; } = "Receive setup comparison";
    public string ComparisonNotes { get; set; } = "";
    public string StationGrid { get; set; } = "";
    public string OutputDirectory { get; set; } = "sessions";
    public double AmountOfSecondsInBufferWithNoMatchIsUncorrelated { get; set; } = 30;
    public double IsCorrelatedDecodeWiggleTimeInSeconds { get; set; } = 2;
    public int SignalFrequencyToleranceHz { get; set; } = 40;
    public bool IncludeLowConfidence { get; set; }
    public int ReceiverTimeoutSeconds { get; set; } = 90;
    public TimeSpan? CaptureDuration { get; set; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ReceiverA.Id) || string.IsNullOrWhiteSpace(ReceiverB.Id) ||
            string.Equals(ReceiverA.Id, ReceiverB.Id, StringComparison.Ordinal))
            throw new ArgumentException("ReceiverA and ReceiverB must have distinct, nonempty WSJT-X IDs.");
        if (!IPAddress.TryParse(Server.Address, out _) || Server.Port is < 1 or > 65535)
            throw new ArgumentException("Use a numeric server IP address and a port between 1 and 65535.");
        if (!double.IsFinite(IsCorrelatedDecodeWiggleTimeInSeconds) ||
            IsCorrelatedDecodeWiggleTimeInSeconds is < 0 or > 120 ||
            !double.IsFinite(AmountOfSecondsInBufferWithNoMatchIsUncorrelated) ||
            AmountOfSecondsInBufferWithNoMatchIsUncorrelated is <= 0 or > 3600 ||
            SignalFrequencyToleranceHz is < 0 or > 3000 ||
            ReceiverTimeoutSeconds is < 1 or > 3600)
            throw new ArgumentException("Check the decode time, frequency, and receiver timeout settings.");
        if (CaptureDuration is { } duration && (duration < TimeSpan.FromSeconds(1) || duration > TimeSpan.FromDays(30)))
            throw new ArgumentException("Capture duration must be between one second and 30 days.");
        if (string.IsNullOrWhiteSpace(OutputDirectory))
            throw new ArgumentException("An output directory is required.");
        if (StationGrid.Length > 0 && !Maidenhead.TryGetCenter(StationGrid, out _))
            throw new ArgumentException("StationGrid must be a 4-, 6-, or 8-character Maidenhead locator.");
    }
}

public sealed class ReceiverSettings
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Antenna { get; set; } = "";
    public string Receiver { get; set; } = "";
    public string FeedLine { get; set; } = "";
    public string GainAndFilters { get; set; } = "";
    public string Notes { get; set; } = "";
    public string DisplayName => string.IsNullOrWhiteSpace(Label) ? Id : Label;
}
