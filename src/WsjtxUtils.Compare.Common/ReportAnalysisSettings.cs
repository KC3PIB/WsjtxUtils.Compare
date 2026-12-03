using WsjtxUtils.Compare.Common.Settings;

namespace WsjtxUtils.Compare.Common;

internal readonly record struct ReportAnalysisSettings(bool IncludeLowConfidence, int Frequency, double PairingSeconds,
    double SlotSeconds, int TimeoutSeconds)
{
    private const string MetadataPrefix = "<meta name=\"wsjtx-compare-analysis\" content=\"";

    public static ReportAnalysisSettings From(CompareSettings settings) => new(settings.IncludeLowConfidence,
        settings.SignalFrequencyToleranceHz, settings.AmountOfSecondsInBufferWithNoMatchIsUncorrelated,
        settings.IsCorrelatedDecodeWiggleTimeInSeconds, settings.ReceiverTimeoutSeconds);

    public string Metadata => MetadataPrefix + Stamp + "\">";

    private string Stamp => FormattableString.Invariant(
        $"v1:{IncludeLowConfidence}:{Frequency}:{PairingSeconds:R}:{SlotSeconds:R}:{TimeoutSeconds}");

    public async Task<SavedReportSettings> CheckSavedReportAsync(string path, CancellationToken token)
    {
        var stamp = Stamp;
        try
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var disposeStream = stream.ConfigureAwait(false);
            using var reader = new StreamReader(stream, leaveOpen: true);
            // The metadata is near the top of the head. Bound reads for older or manually edited reports.
            var buffer = new char[4096];
            var read = await reader.ReadBlockAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            return ReadMetadata(buffer.AsSpan(0, read), stamp);
        }
        catch (IOException)
        {
            return SavedReportSettings.Unknown;
        }
        catch (UnauthorizedAccessException)
        {
            return SavedReportSettings.Unknown;
        }
    }

    private static SavedReportSettings ReadMetadata(ReadOnlySpan<char> html, string stamp)
    {
        var start = html.IndexOf(MetadataPrefix, StringComparison.Ordinal);
        if (start < 0)
            return SavedReportSettings.Unknown;
        var content = html[(start + MetadataPrefix.Length)..];
        var end = content.IndexOf('"');
        if (end < 0 || !content[..end].StartsWith("v1:", StringComparison.Ordinal))
            return SavedReportSettings.Unknown;
        return content[..end].SequenceEqual(stamp) ? SavedReportSettings.Matching : SavedReportSettings.Different;
    }
}

internal enum SavedReportSettings
{
    Unknown,
    Matching,
    Different
}
