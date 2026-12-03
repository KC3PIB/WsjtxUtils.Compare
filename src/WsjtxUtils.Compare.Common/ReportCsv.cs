using CsvHelper;
using System.Globalization;
using WsjtxUtils.WsjtxMessages.QsoParsing;

namespace WsjtxUtils.Compare.Common;

internal sealed class ReportCsv : IAsyncDisposable
{
    private static readonly string[] CommonColumns =
    [
        "SessionStartedUtc", "SessionLabel", "ReceiverGrid", "AClientId", "ASetup", "BClientId", "BSetup",
        "SlotUtc", "Band", "Mode", "Submode", "PeriodSeconds", "FastMode", "DialFrequencyHz", "Outcome",
        "NormalizedMessage", "TransmitterGrid", "DistanceKm", "InitialBearingDegrees", "WsprTxPowerDbm",
        "UsedForPairedSnr", "SnrDeltaDb", "TimingDeltaSeconds",
        "FrequencyDeltaHz", "ReceiptDeltaMilliseconds"
    ];

    private static readonly string[] ObservationColumns =
    [
        "DecodeUtc", "ReceivedUtc", "Message", "TxCallsign", "AddressedCallsign", "TxGrid", "Exchange", "QsoState",
        "SnrDb", "TimingOffsetSeconds", "DecodedFrequencyHz", "AudioOffsetHz", "LowConfidence", "WsprDriftHz"
    ];

    private static readonly CsvWriterOptions WriterOptions = CsvWriterOptions.Default with
    {
        Quoting = CsvQuoting.WhenNeededOrWhitespace
    };

    private readonly CsvWriter _csv;
    private readonly string _sessionStarted;
    private readonly string _sessionLabel;
    private readonly string _grid;
    private readonly string _clientA;
    private readonly string _clientB;
    private readonly string _setupA;
    private readonly string _setupB;

    public ReportCsv(string path, SessionHeader header, string grid)
    {
        var settings = header.Settings;
        _sessionStarted = FormatUtc(header.StartedAt);
        _sessionLabel = ProtectText(settings.SessionLabel);
        _grid = ProtectText(grid);
        _clientA = ProtectText(settings.ReceiverA.Id);
        _setupA = ProtectText(ReportHtml.SetupName(settings.ReceiverA, "A"));
        _clientB = ProtectText(settings.ReceiverB.Id);
        _setupB = ProtectText(ReportHtml.SetupName(settings.ReceiverB, "B"));

        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 16 * 1024, FileOptions.Asynchronous);
        try
        {
            _csv = CsvWriter.Create(stream, WriterOptions);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public ValueTask WriteHeaderAsync(CancellationToken cancellationToken)
    {
        foreach (var column in CommonColumns)
            _csv.WriteField(column);
        foreach (var column in ObservationColumns)
            _csv.WriteField("A" + column);
        foreach (var column in ObservationColumns)
            _csv.WriteField("B" + column);
        return _csv.EndRecordAsync(cancellationToken);
    }

    public ValueTask WriteAsync(ReportRow row, bool usedForPairedSnr, (double Km, double? Bearing)? path,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var first = row.First;
        var tuning = first.Tuning;
        _csv.WriteField(_sessionStarted);
        _csv.WriteField(_sessionLabel);
        _csv.WriteField(_grid);
        _csv.WriteField(_clientA);
        _csv.WriteField(_setupA);
        _csv.WriteField(_clientB);
        _csv.WriteField(_setupB);
        _csv.WriteField(FormatUtc(first.Slot));
        _csv.WriteField(Radio.Band(tuning.DialHz));
        _csv.WriteField(ProtectText(tuning.Mode));
        _csv.WriteField(ProtectText(tuning.SubMode));
        _csv.WriteField(tuning.Period);
        WriteFlag(tuning.FastMode);
        _csv.WriteField(tuning.DialHz);
        _csv.WriteField(row.Paired ? "Both" : row.A is not null ? "AOnly" : "BOnly");
        _csv.WriteField(ProtectText(first.Message));
        _csv.WriteField(ProtectText(row.Grid));
        _csv.WriteField(path?.Km);
        _csv.WriteField(path?.Bearing);
        _csv.WriteField(first.Wspr?.Power);
        WriteFlag(usedForPairedSnr);
        _csv.WriteField(row.Paired ? row.SnrDifference : (double?)null);
        WriteTiming(row.Paired ? row.TimingDifference : double.NaN);
        _csv.WriteField(row.Paired ? row.FrequencyDifference : (double?)null);
        _csv.WriteField(row.Paired ? (row.Reception.B!.ReceivedAt - row.Reception.A!.ReceivedAt).TotalMilliseconds : (double?)null);
        WriteObservation(row.Reception.A, row.A);
        WriteObservation(row.Reception.B, row.B);
        return _csv.EndRecordAsync(cancellationToken);
    }

    private void WriteObservation(Observation? observation, WsjtxQso? qso)
    {
        if (observation is null || qso is null)
        {
            foreach (var _ in ObservationColumns)
                _csv.WriteField((string?)null);
            return;
        }

        _csv.WriteField(FormatUtc(observation.DecodeAt));
        _csv.WriteField(FormatUtc(observation.ReceivedAt));
        _csv.WriteField(observation.Wspr is null ? ProtectText(observation.Source.Message) : null);
        _csv.WriteField(ProtectText(qso.DECallsign));
        _csv.WriteField(ProtectText(qso.DXCallsign));
        _csv.WriteField(ProtectText(qso.GridSquare));
        _csv.WriteField(observation.Wspr is null ? ProtectText(qso.Report, allowSignedNumber: true) : null);
        _csv.WriteField(observation.Wspr is null ? qso.QsoState.ToString() : null);
        _csv.WriteField(observation.Source.Snr);
        var timing = observation.Source.OffsetTimeSeconds;
        _csv.WriteField(float.IsFinite(timing) ? timing : (float?)null);
        _csv.WriteField(observation.FrequencyHz);
        _csv.WriteField(((Int128)observation.FrequencyHz - observation.Tuning.DialHz).ToString(CultureInfo.InvariantCulture));
        WriteFlag(observation.Source.LowConfidence);
        _csv.WriteField(observation.Wspr?.FrequencyDriftHz);
    }

    private void WriteTiming(double value) => _csv.WriteField(double.IsFinite(value) ? value : (double?)null);

    private void WriteFlag(bool value) => _csv.WriteField(value ? "true" : "false");

    private static string FormatUtc(DateTimeOffset value) => value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static string ProtectText(string text, bool allowSignedNumber = false)
    {
        var trimmed = text.AsSpan().TrimStart();
        if (text.Length == 0)
            return text;
        var leadingWhitespace = text.AsSpan(0, text.Length - trimmed.Length);
        if (text[0] != '\'' && !leadingWhitespace.ContainsAny('\t', '\r', '\n') &&
            (trimmed.IsEmpty || trimmed[0] is not ('=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠')))
            return text;
        if (allowSignedNumber && int.TryParse(text.AsSpan(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
            return text;
        // Escape a literal leading apostrophe as well so programmatic imports can reverse the prefix.
        return "'" + text;
    }

    public ValueTask DisposeAsync() => _csv.DisposeAsync();
}
