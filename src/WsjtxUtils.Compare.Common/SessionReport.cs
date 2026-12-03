using Microsoft.Data.Sqlite;
using WsjtxUtils.WsjtxMessages.QsoParsing;

namespace WsjtxUtils.Compare.Common;

public static class SessionReport
{
    public const string FileName = "report.html";
    public const string CsvFileName = "receptions-v1.csv";

    internal const int DiskSortThresholdBytes = 16 * 1024 * 1024;

    public static Task GenerateAsync(string directory, ReportOptions? options = null,
        CancellationToken cancellationToken = default) =>
        GenerateAsync(directory, options, DiskSortThresholdBytes, cancellationToken);

    internal static Task GenerateAsync(string directory, ReportOptions? options, long diskSortThresholdBytes,
        CancellationToken cancellationToken = default) =>
        ReplayAsync(directory, options, diskSortThresholdBytes, PublishAsync, cancellationToken);

    private static Task PublishAsync(string directory, SessionAnalysis analysis, IEnumerable<Reception> receptions,
        CancellationToken cancellationToken)
    {
        return ReportPublisher.PublishAsync(directory, [CsvFileName, FileName], WriteFilesAsync, cancellationToken);

        async Task WriteFilesAsync(string stagingDirectory)
        {
            var summary = new ReportAggregates(analysis, cancellationToken);
            await WriteDecodesAsync(stagingDirectory, analysis, receptions, summary, cancellationToken).ConfigureAwait(false);
            var stream = new FileStream(Path.Combine(stagingDirectory, FileName), FileMode.CreateNew, FileAccess.Write,
                FileShare.None, bufferSize: 16 * 1024, FileOptions.Asynchronous);
            var writer = new StreamWriter(stream);
            await using (writer.ConfigureAwait(false))
                await ReportHtml.WriteAsync(writer, analysis, summary, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static async Task ReplayAsync(string directory, ReportOptions? options, long diskSortThresholdBytes,
        Func<string, SessionAnalysis, IEnumerable<Reception>, CancellationToken, Task> consume, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var journal = new FileStream(Path.Combine(directory, SessionJournal.FileName), FileMode.Open,
                FileAccess.Read, FileShare.None, bufferSize: 16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using (journal.ConfigureAwait(false))
            {
                using var store = journal.Length >= diskSortThresholdBytes ? ReportObservationStore.Create() : null;
                List<Observation>? observations = store is null ? [] : null;
                Action<Observation> observe = store is null ? observations!.Add : store.Add;
                var analysis = await SessionAnalysis.ReadJournalAsync(journal, options, observe, cancellationToken).ConfigureAwait(false);
                var ordered = store is null ? observations!.OrderBy(o => o.Slot) : store.Read(cancellationToken);
                await consume(directory, analysis, analysis.Match(ordered, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (SqliteException ex)
        {
            throw new IOException($"The temporary report database failed: {ex.Message}", ex);
        }
    }

    private static async Task WriteDecodesAsync(string directory, SessionAnalysis analysis, IEnumerable<Reception> receptions,
        ReportAggregates summary, CancellationToken cancellationToken)
    {
        var csv = new ReportCsv(Path.Combine(directory, CsvFileName), analysis.Header, analysis.StationGrid);
        await using var disposeCsv = csv.ConfigureAwait(false);
        await csv.WriteHeaderAsync(cancellationToken).ConfigureAwait(false);

        foreach (var reception in receptions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = new ReportRow(reception, reception.A?.ToQso(), reception.B?.ToQso());
            var (usedForPairedSnr, path) = summary.Add(row);
            await csv.WriteAsync(row, usedForPairedSnr, path, cancellationToken).ConfigureAwait(false);
        }
    }
}

internal readonly record struct ReportRow(Reception Reception, WsjtxQso? A, WsjtxQso? B)
{
    public Observation First => Reception.First;
    public bool Paired => Reception.Paired;
    public bool FlaggedPair => Reception.FlaggedPair;
    public double SnrDifference => Reception.SnrDifference;
    public double TimingDifference => (double)B!.Source.OffsetTimeSeconds - A!.Source.OffsetTimeSeconds;
    public double FrequencyDifference => Radio.FrequencyDifference(Reception.A!.FrequencyHz, Reception.B!.FrequencyHz);
    public string Grid => A is { GridSquare.Length: > 0 } a ? a.GridSquare : B?.GridSquare ?? "";
}
