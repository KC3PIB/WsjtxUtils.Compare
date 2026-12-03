using System.Globalization;
using System.Net;
using WsjtxUtils.Compare.Common.Settings;
using System.Runtime.CompilerServices;

namespace WsjtxUtils.Compare.Common;

internal static class ReportHtml
{
    public static Task WriteAsync(TextWriter writer, SessionAnalysis analysis, ReportAggregates summary,
        CancellationToken cancellationToken) => WriteHtmlAsync(new Output(writer, cancellationToken), analysis, summary);

    internal static async Task<string> ReadStylesAsync(CancellationToken cancellationToken)
    {
        var baseStyles = await ReportDashboard.ReadAssetAsync("base.css", cancellationToken).ConfigureAwait(false);
        var dashboardStyles = await ReportDashboard.ReadAssetAsync("dashboard.css", cancellationToken).ConfigureAwait(false);
        return baseStyles + dashboardStyles;
    }

    private static async Task WriteHtmlAsync(Output writer, SessionAnalysis analysis, ReportAggregates summary)
    {
        var settings = analysis.Header.Settings;
        var sessionLabel = string.IsNullOrWhiteSpace(settings.SessionLabel) ? "Receive setup comparison" : settings.SessionLabel;
        var total = summary.Total.Summarize();
        var measurements = summary.Measurements.Summarize();
        var listening = TimeSpan.FromTicks(analysis.Listening.Sum(i => (i.Until - i.From).Ticks));
        var styles = await ReadStylesAsync(writer.CancellationToken).ConfigureAwait(false);
        await writer.WriteAsync($"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            {ReportAnalysisSettings.From(settings).Metadata}
            <title>{E(sessionLabel)} | WsjtxUtils.Compare</title>
            <style>
            {styles.TrimEnd()}
            </style>
            </head>
            <body>
            <a class="skip-link" tabindex="0" href="#report-content">Skip to report content</a>
            <header>
              <div class="shell">
                <div class="masthead">
                  <h1>{E(sessionLabel)}</h1>
                  <p>{Utc(analysis.Header.StartedAt)} to {Utc(analysis.EndedAt)} UTC</p>
                </div>
                <div class="masthead-meta">
                  <div class="setup-key">
                    <span><b>A</b> <span id="setup-name-a">{E(SetupName(settings.ReceiverA, "A"))}</span></span>
                    <span><b>B</b> <span id="setup-name-b">{E(SetupName(settings.ReceiverB, "B"))}</span></span>
                  </div>
                  <nav aria-label="Report sections">
                    <a href="#analysis" id="chart-nav" hidden>Finding</a>
                    <a href="#reception" id="reception-nav" hidden>Time</a>
                    <a href="#diagnostics" id="diagnostics-nav" hidden>Diagnostics</a>
                    <a href="#stations" id="stations-nav" hidden>Direction &amp; stations</a>
                    <a href="#results">Methods &amp; data</a>
                  </nav>
                </div>
              </div>
            </header>
            <main class="shell" id="report-content" tabindex="-1">
            """);
        if (!string.IsNullOrWhiteSpace(settings.ComparisonNotes))
            await writer.WriteAsync($"<section class=\"comparison-notes\"><h2>What changed</h2><p>{E(settings.ComparisonNotes.Trim())}</p></section>");

        var caution = !analysis.Complete || listening == TimeSpan.Zero || summary.Count == 0;
        if (caution)
        {
            await writer.WriteLineAsync("<section class=\"capture-notices\" aria-labelledby=\"capture-status\"><h2 id=\"capture-status\">Capture notice</h2>");
            if (!analysis.Complete)
                await writer.WriteLineAsync("<p class=\"notice\">Capture ended without a shutdown marker. Results stop at the last readable event.</p>");
            if (listening == TimeSpan.Zero)
                await writer.WriteLineAsync("<p class=\"notice\">No comparable listening time. Check that both receiver IDs reported status with matching tuning and mode.</p>");
            else if (summary.Count == 0)
                await writer.WriteLineAsync("<p class=\"notice\">No qualifying decodes during the comparable listening time.</p>");
            await writer.WriteLineAsync("<a href=\"#quality\">See capture quality</a></section>");
        }
        await ReportDashboard.WriteAsync(writer.Writer, summary.Charts.Finish(writer.CancellationToken),
            writer.CancellationToken).ConfigureAwait(false);
        await writer.WriteAsync($"""
              <section id="results">
                <h2>Entire session</h2>
                <p>Results across all captured bands and modes.</p>
                <div class="report-links" role="group" aria-label="Report data and methods">
                  <a href="{SessionReport.CsvFileName}" download>Download analysis CSV</a>
                  <a href="#csv-guide">CSV field guide</a>
                  <a href="#receivers">Setup details</a>
                  <a href="#quality">Capture quality &amp; methods</a>
                </div>
                <dl class="metrics">
                  {Metric("Both heard", Count(total.Both))}
                  {Metric("Flagged shared", Count(total.FlaggedPairs))}
                  {Metric("A only", Count(total.OnlyA))}
                  {Metric("B only", Count(total.OnlyB))}
                  {Metric("Comparable time", Duration(listening))}
                </dl>
            """);
        if (total.FlaggedPairs > 0)
        {
            var flaggedOnBoth = total.FlaggedPairs - summary.FlaggedOnAOnly - summary.FlaggedOnBOnly;
            await writer.WriteLineAsync($"""
                <p>Low-confidence flags among shared decodes · {Count(summary.FlaggedOnAOnly)} on A only · {Count(summary.FlaggedOnBOnly)} on B only · {Count(flaggedOnBoth)} on both</p>
                """);
        }
        var confidenceNote = settings.IncludeLowConfidence
            ? "SNR statistics include low-confidence decodes in this report."
            : "Paired SNR statistics use decodes with normal confidence on both receivers.";
        await writer.WriteAsync($"""
              <p>{Count(total.StationCount)} identified transmitting stations · {Count(total.AStations)} heard by A · {Count(total.BStations)} heard by B</p>
              <h3>Signal measurements</h3>
              <p>Measurements come from local WSJT-X decodes. Paired differences are B minus A for transmissions both receivers decoded. {confidenceNote} The middle 80% spans the 10th to 90th percentile of the observed values.</p>
            """);

        await TableAsync(writer, "Signal measurements", ["Measurement", "Count", "Median", "Middle 80%"],
        [
            Measurement("Paired SNR difference", "dB", measurements.PairedSnr, signed: true),
            Measurement("A-only SNR", "dB", measurements.OnlyASnr),
            Measurement("B-only SNR", "dB", measurements.OnlyBSnr),
            Measurement("Paired timing offset difference", "s", measurements.Timing, signed: true),
            Measurement("Paired frequency difference", "Hz", measurements.Frequency, signed: true)
        ]).ConfigureAwait(false);
        await writer.WriteLineAsync("<h3>SNR distribution</h3>");
        await DistributionAsync(writer, "Paired difference (dB)", measurements.PairedBins, MeasurementAccumulator.PairedBinWidth)
            .ConfigureAwait(false);
        await DistributionAsync(writer, "A-only SNR (dB)", measurements.OnlyABins, MeasurementAccumulator.ExclusiveBinWidth)
            .ConfigureAwait(false);
        await DistributionAsync(writer, "B-only SNR (dB)", measurements.OnlyBBins, MeasurementAccumulator.ExclusiveBinWidth)
            .ConfigureAwait(false);
        await writer.WriteLineAsync("</section><section id=\"patterns\"><h2>Reception patterns</h2>");

        var bands = summary.Bands;
        var durations = analysis.Listening.GroupBy(i => (Band: Radio.Band(i.Tuning.DialHz), i.Tuning.Mode))
            .ToDictionary(g => g.Key, g => TimeSpan.FromTicks(g.Sum(i => (i.Until - i.From).Ticks)));
        var bandModes = bands.Keys.Union(durations.Keys)
            .OrderBy(key => key.Band, StringComparer.Ordinal).ThenBy(key => key.Mode, StringComparer.Ordinal).ToArray();
        await TableAsync(writer, "Results by band and mode",
            ["Band / mode", "Comparable time", "Both", "Flagged shared", "A only", "B only", "Stations", "Median Δ SNR"],
            bandModes.Select(key =>
                AggregateRow($"{key.Band} / {key.Mode}", bands.GetValueOrDefault(key),
                    Duration(durations.GetValueOrDefault(key))))).ConfigureAwait(false);
        await writer.WriteLineAsync("<details><summary>Results by UTC hour</summary>");
        var hourlyDurations = ListeningByHour(analysis.Listening);
        var hourlyRows = summary.Hours;
        await TableAsync(writer, "Results by UTC hour",
            ["Hour / band / mode", "Comparable time", "Both", "Flagged shared", "A only", "B only", "Stations", "Median Δ SNR"],
            hourlyRows.Keys.Union(hourlyDurations.Keys).OrderBy(k => k.Hour)
                .ThenBy(k => k.Band, StringComparer.Ordinal).ThenBy(k => k.Mode, StringComparer.Ordinal)
                .Select(k => AggregateRow($"{Utc(k.Hour, "yyyy-MM-dd HH:mm")} / {k.Band} / {k.Mode}",
                    hourlyRows.GetValueOrDefault(k), Duration(hourlyDurations.GetValueOrDefault(k))))).ConfigureAwait(false);
        await writer.WriteLineAsync("</details>");
        await GeographyAsync(writer, analysis, summary).ConfigureAwait(false);
        await writer.WriteLineAsync("</section><section id=\"receivers\"><h2>Receiver setup</h2><div class=\"receivers\">");
        await ReceiverAsync(writer, "A", settings.ReceiverA, analysis.A).ConfigureAwait(false);
        await ReceiverAsync(writer, "B", settings.ReceiverB, analysis.B).ConfigureAwait(false);
        await writer.WriteLineAsync("</div></section><section id=\"quality\"><h2>Capture quality</h2><p><a href=\"#receivers\">Receiver setup</a></p>");
        if (analysis.Transport is { } transport)
        {
            await writer.WriteLineAsync("<p>UDP counts cover datagrams delivered to Compare. Packets lost before delivery are unmeasured. Analysis exclusions below can also apply to saved observations.</p>");
            await TableAsync(writer, "UDP capture diagnostics", ["Metric", "Count"],
                [
                    ["Received datagrams", Count(transport.Received)],
                    ["Accepted receiver packets", Count(transport.Accepted)],
                    ["Rejected datagrams", Count(transport.Rejected)],
                    ["Oversized datagrams", Count(transport.Oversized)],
                    ["Unreadable or unsupported datagrams", Count(transport.UnreadableOrUnsupported)],
                    ["Unexpected receiver IDs", Count(transport.UnexpectedReceiver)],
                    ["Conflicting receiver endpoints", Count(transport.EndpointConflicts)],
                    ["Socket receive retries", Count(transport.SocketRetries)]
                ]).ConfigureAwait(false);
        }
        await TableAsync(writer, "Excluded observations", ["Reason", "Count"],
            analysis.Exclusions.Select(pair => new[] { pair.Key, Count(pair.Value) })).ConfigureAwait(false);
        await writer.WriteLineAsync("<details><summary>Receiver timeline</summary>");
        await TableAsync(writer, "Receiver timeline", ["UTC timestamp", "Receiver", "Reported state", "Dial frequency", "Mode", "Configuration"],
            analysis.A.Changes.Select(c => (Side: "A", Change: c))
                .Concat(analysis.B.Changes.Select(c => (Side: "B", Change: c))).OrderBy(x => x.Change.At)
                .Select(x => new[]
                {
                    Utc(x.Change.At, "yyyy-MM-dd HH:mm:ss.fff"), x.Side, x.Change.State.Description,
                    x.Change.State.Tuning is { } tune ? Count(tune.DialHz) + " Hz" : "—",
                    x.Change.State.Tuning?.Mode ?? "—", Empty(x.Change.State.Configuration)
                })).ConfigureAwait(false);
        await writer.WriteAsync($"""
            </details>
            <details id="csv-guide">
              <summary>CSV field guide</summary>
              <p>Each row represents one transmission counted in the comparison. Filter Outcome to Both, AOnly, or BOnly.
                To reproduce the paired SNR statistics, filter UsedForPairedSnr to true and summarize SnrDeltaDb.</p>
              <p>SlotUtc is the nominal transmission start. DecodeUtc is the time reported by WSJT-X. ReceivedUtc is the
                packet arrival time on the capture computer. All timestamps are UTC. Frequency is in hertz, SNR in decibels,
                timing offsets in seconds, and packet arrival differences in milliseconds. Pair differences are B minus A.</p>
              <p>A and B observation fields are blank when that receiver did not produce a qualifying decode.
                Timing is blank when unavailable. WSPR rows use reported transmitter power in dBm and drift in hertz.
                Exchange is parsed message content. ReceiverGrid is the local station and TransmitterGrid is the remote
                grid used by the report. Distance and bearing use grid centers. WSPR supplies structured fields and has
                no original message string.</p>
              <p>The export uses UTF-8, comma-separated fields, and a decimal point. Text that could be interpreted as a spreadsheet
                formula may have a protective leading apostrophe. The capture journal retains original packet values and excluded
                observations. Comparable listening time, including quiet cycles, is available in the report.</p>
            </details>
            <h3>How to read these results</h3>
            <ul>
              <li>Comparable time requires active clients, known status, the same dial frequency, mode, submode and period, and neither client reporting transmit. Each counted transmission requires this state for its full slot.</li>
              <li>Comparable time is rounded to the nearest second. Positive durations under one second are shown as &lt;1 s.</li>
              <li>Keep Monitor on for both clients. WSJT-X status does not expose the Monitor switch, audio dropouts, or the signals missed by both decoders.</li>
              <li>Pairs use the same UTC slot and normalized message, within {settings.SignalFrequencyToleranceHz} Hz and {Number(settings.AmountOfSecondsInBufferWithNoMatchIsUncorrelated)} s of each other's receipt. Slot time tolerance is {Number(settings.IsCorrelatedDecodeWiggleTimeInSeconds)} s and is capped below half the period. Ambiguous decodes are counted in exclusions.</li>
              <li>A shared decode is flagged when either receiver reports low confidence. Flagged pairs count as heard by both.
                {(settings.IncludeLowConfidence ? "This report includes low-confidence decodes in all figures." : "This report excludes flagged pairs from SNR statistics and omits unpaired low-confidence decodes.")}</li>
              <li>These are receive SNR measurements for the recorded setups. Document what changed between the two setups. Keeping other conditions consistent helps isolate the effect of that change.</li>
            </ul>
            </section>
            </main>
            {Footer}
            """);
        // Embed the table keyboard behavior so saved session reports work offline.
        var tableNavigation = await ReportDashboard.ReadAssetAsync("table-navigation.js", writer.CancellationToken)
            .ConfigureAwait(false);
        await writer.WriteLineAsync($"""
            <script>
            {tableNavigation.TrimEnd()}
            </script>
            </body>
            </html>
            """);
    }

    private static async Task GeographyAsync(Output writer, SessionAnalysis analysis, ReportAggregates summary)
    {
        var stationGrid = analysis.StationGrid;
        await writer.WriteLineAsync("<details><summary>Distance and bearing</summary>");
        await writer.WriteLineAsync($"<p>{Count(summary.WithGrid)} of {Count(summary.Count)} transmissions include a usable transmitting grid.</p>");
        if (stationGrid.Length == 0)
            await writer.WriteLineAsync("<p>Set StationGrid or record the same valid station grid from both WSJT-X receivers to calculate paths.</p>");
        else
        {
            var source = analysis.SharedReportedGrid is not null ? " Both WSJT-X receivers reported this station grid." : "";
            await writer.WriteLineAsync($"<p>Paths from {E(stationGrid)} are approximate and use Maidenhead grid centers.{source}</p>");
            string[] headings = ["Band / mode / path", "Both", "Flagged shared", "A only", "B only", "Stations", "Median Δ SNR"];
            await TableAsync(writer, "Distance by band and mode", headings,
                PathRows(summary.Distances, DistanceLabels)).ConfigureAwait(false);
            await TableAsync(writer, "Bearing by band and mode", headings,
                PathRows(summary.Bearings, Compass)).ConfigureAwait(false);
        }
        await writer.WriteLineAsync("</details>");
    }

    private static readonly string[] DistanceLabels = ["<500 km", "500–1,499 km", "1,500–2,999 km", "3,000–5,999 km", "6,000+ km"];
    private static readonly string[] Compass = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];

    private static Dictionary<(DateTimeOffset Hour, string Band, string Mode), TimeSpan> ListeningByHour(
        IEnumerable<ListeningInterval> intervals)
    {
        var result = new Dictionary<(DateTimeOffset, string, string), TimeSpan>();
        foreach (var interval in intervals)
        {
            var at = interval.From;
            while (at < interval.Until)
            {
                var hour = ReportAggregates.Hour(at);
                var boundary = hour.AddHours(1);
                var end = boundary < interval.Until ? boundary : interval.Until;
                var key = (hour, Radio.Band(interval.Tuning.DialHz), interval.Tuning.Mode);
                result[key] = result.GetValueOrDefault(key) + (end - at);
                at = end;
            }
        }
        return result;
    }

    private static IEnumerable<string[]> PathRows(
        Dictionary<(string Band, string Mode, int Bin), SummaryAccumulator> groups, string[] labels) =>
        groups.OrderBy(g => g.Key.Band, StringComparer.Ordinal).ThenBy(g => g.Key.Mode, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Bin)
            .Select(g => AggregateRow($"{g.Key.Band} / {g.Key.Mode} / {labels[g.Key.Bin]}", g.Value));

    private static string[] AggregateRow(string name, SummaryAccumulator? summary, string? duration = null)
    {
        var s = summary?.Summarize() ?? default;
        var median = s.Median is { } value ? Signed(value) + " dB" : "—";
        return [name, .. duration is null ? [] : new[] { duration }, Count(s.Both), Count(s.FlaggedPairs),
            Count(s.OnlyA), Count(s.OnlyB), Count(s.StationCount), median];
    }

    private static string[] Measurement(string name, string unit, SignalMeasurement measurement, bool signed = false)
    {
        if (measurement.Count == 0)
            return [name, "0", "—", "—"];
        return [name, Count(measurement.Count), Format(measurement.Median) + " " + unit,
            Format(measurement.Lower) + " to " + Format(measurement.Upper) + " " + unit];

        string Format(double value) => signed ? Signed(value) : Number(value);
    }

    private static async Task DistributionAsync(Output writer, string name,
        IReadOnlyList<(double From, int Count)> bins, int width)
    {
        if (bins.Count == 0)
            return;
        var max = bins.Max(bin => bin.Count);
        await writer.WriteLineAsync($"<details><summary>{E(name)}</summary><ul class=\"bars\" aria-label=\"{E(name)}\">");
        foreach (var bin in bins)
            await writer.WriteLineAsync($"""
                <li><span>{Number(bin.From)} to {Number(bin.From + width - 1)}</span>
                <span class="bar" aria-hidden="true"><span style="width:{Number(100.0 * bin.Count / max)}%"></span></span>
                <strong>{Count(bin.Count)}</strong></li>
                """);
        await writer.WriteLineAsync("</ul></details>");
    }

    private static async Task ReceiverAsync(Output writer, string side, ReceiverSettings settings, ReceiverTimeline timeline)
    {
        await writer.WriteLineAsync($"<article><h3>{E(SetupName(settings, side))} <span>({side})</span></h3><dl>");
        await writer.WriteLineAsync(Metric("WSJT-X ID", settings.Id));
        await writer.WriteLineAsync(Metric("Software", Empty(string.Join(", ", timeline.Versions.Where(v => v.Length > 0).Order(StringComparer.Ordinal)))));
        (string Label, string Value)[] details =
        [
            ("Antenna", settings.Antenna), ("Receiver", settings.Receiver), ("Feed line", settings.FeedLine),
            ("Gain and filters", settings.GainAndFilters), ("Notes", settings.Notes)
        ];
        foreach (var (label, value) in details)
        {
            if (!string.IsNullOrWhiteSpace(value))
                await writer.WriteLineAsync(Metric(label, value));
        }
        await writer.WriteLineAsync("</dl></article>");
    }

    private static async Task TableAsync(Output writer, string caption, string[] headings, IEnumerable<string[]> rows)
    {
        using var data = rows.GetEnumerator();
        if (!data.MoveNext())
        {
            await writer.WriteLineAsync($"<p class=\"muted\">{E(caption)} · No data</p>");
            return;
        }
        await writer.WriteLineAsync($"<div class=\"table-wrap\" role=\"region\" aria-label=\"{E(caption)}\" tabindex=\"0\"><table>");
        await writer.WriteLineAsync($"<caption>{E(caption)}</caption><thead><tr>");
        foreach (var heading in headings)
            await writer.WriteLineAsync($"<th scope=\"col\">{E(heading)}</th>");
        await writer.WriteLineAsync("</tr></thead><tbody>");
        do
        {
            var row = data.Current;
            await writer.WriteAsync($"<tr><th scope=\"row\">{E(row[0])}</th>");
            for (var i = 1; i < row.Length; i++)
                await writer.WriteAsync($"<td>{E(row[i])}</td>");
            await writer.WriteLineAsync("</tr>");
        } while (data.MoveNext());
        await writer.WriteLineAsync("</tbody></table></div>");
    }

    internal static string SetupName(ReceiverSettings settings, string side) =>
        string.IsNullOrWhiteSpace(settings.Label) ? $"Setup {side}" : settings.Label.Trim();

    private static string Metric(string name, string value) => $"<div><dt>{E(name)}</dt><dd>{E(value)}</dd></div>";
    internal static string E(string value) => WebUtility.HtmlEncode(value);
    internal static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    internal static string Signed(double value) => value.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture);
    private static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);
    private static string Count(ulong value) => value.ToString("N0", CultureInfo.InvariantCulture);
    internal static string Utc(DateTimeOffset value, string format = "yyyy-MM-dd HH:mm:ss") =>
        value.ToString(format, CultureInfo.InvariantCulture);
    internal static string Duration(TimeSpan value)
    {
        if (value.Ticks == 0)
            return "0 s";
        if (value.Ticks < TimeSpan.TicksPerSecond)
            return "<1 s";

        // Round once, after summing all applicable intervals. Match dashboard.js.
        var seconds = value.Ticks / TimeSpan.TicksPerSecond;
        if (value.Ticks % TimeSpan.TicksPerSecond >= TimeSpan.TicksPerSecond / 2)
            seconds++;
        if (seconds < 60)
            return FormattableString.Invariant($"{seconds} s");
        if (seconds < 3600)
            return FormattableString.Invariant($"{seconds / 60}m {seconds % 60}s");
        return FormattableString.Invariant($"{seconds / 3600}h {seconds / 60 % 60}m {seconds % 60}s");
    }
    private static string Empty(string value) => string.IsNullOrWhiteSpace(value) ? "—" : value;

    private readonly record struct Output(TextWriter Writer, CancellationToken CancellationToken)
    {
        public ConfiguredTaskAwaitable WriteAsync(string text) =>
            Writer.WriteAsync(text.AsMemory(), CancellationToken).ConfigureAwait(false);

        public ConfiguredTaskAwaitable WriteLineAsync(string text) =>
            Writer.WriteLineAsync(text.AsMemory(), CancellationToken).ConfigureAwait(false);
    }

    internal const string Footer = """
        <footer class="report-footer">
          <p class="shell">Created with <a href="https://github.com/KC3PIB/WsjtxUtils.Compare" aria-label="WsjtxUtils.Compare on GitHub">WsjtxUtils.Compare</a></p>
        </footer>
        """;
}
