using System.Globalization;
using static WsjtxUtils.Compare.Common.ReportHtml;

namespace WsjtxUtils.Compare.Common;

public static class RunComparisonReport
{
    private const int MaximumRadius = 31;

    public static async Task GenerateAsync(string output, IReadOnlyList<string> sessionDirectories,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(output);
        ArgumentNullException.ThrowIfNull(sessionDirectories);
        if (sessionDirectories.Count < 2)
            throw new ArgumentException("Choose at least two session directories.", nameof(sessionDirectories));
        var comparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var directories = sessionDirectories.Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))).ToArray();
        if (directories.Distinct(comparer).Count() != directories.Length)
            throw new ArgumentException("Choose each session directory once.", nameof(sessionDirectories));

        var destination = Path.GetFullPath(output);
        var outputDirectory = Path.GetDirectoryName(destination)!;
        var outputName = Path.GetFileName(destination);
        if (!string.Equals(Path.GetExtension(destination), ".html", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose an output filename ending in .html.", nameof(output));
        if (comparer.Equals(outputName, SessionReport.FileName) &&
            (directories.Contains(outputDirectory, comparer) || File.Exists(Path.Combine(outputDirectory, SessionJournal.FileName))))
            throw new ArgumentException("Choose a different output filename to preserve the session report.", nameof(output));

        var runs = new List<Run>(directories.Length);
        foreach (var directory in directories)
        {
            await SessionReport.ReplayAsync(directory, null, SessionReport.DiskSortThresholdBytes,
                ReadRunAsync, cancellationToken).ConfigureAwait(false);
        }

        var styles = await ReadStylesAsync(cancellationToken).ConfigureAwait(false);
        var comparisonStyles = await ReportDashboard.ReadAssetAsync("comparison.css", cancellationToken).ConfigureAwait(false);
        await ReportPublisher.PublishAsync(outputDirectory, [outputName], WriteFileAsync, cancellationToken).ConfigureAwait(false);

        async Task ReadRunAsync(string directory, SessionAnalysis analysis, IEnumerable<Reception> receptions, CancellationToken token)
        {
            var run = ReadRun(directory, analysis, receptions, token);
            var report = Path.Combine(directory, SessionReport.FileName);
            if (File.Exists(report))
                run = run with { SavedReport = await run.Rules.CheckSavedReportAsync(report, token).ConfigureAwait(false) };
            runs.Add(run);
        }

        async Task WriteFileAsync(string stagingDirectory)
        {
            var stream = new FileStream(Path.Combine(stagingDirectory, outputName), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, bufferSize: 16 * 1024, FileOptions.Asynchronous);
            var writer = new StreamWriter(stream);
            await using (writer.ConfigureAwait(false))
            {
                await WriteAsync(writer, outputDirectory, runs, styles + "\n" + comparisonStyles, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private static Run ReadRun(string directory, SessionAnalysis analysis, IEnumerable<Reception> receptions, CancellationToken token)
    {
        var settings = analysis.Header.Settings;
        var series = new Dictionary<BandMode, RunSeries>();
        foreach (var interval in analysis.Listening)
        {
            token.ThrowIfCancellationRequested();
            GetSeries(interval.Tuning).ComparableTime += interval.Until - interval.From;
        }
        foreach (var reception in receptions)
        {
            token.ThrowIfCancellationRequested();
            var group = GetSeries(reception.First.Tuning);
            group.Counts.Add(reception);
            if (reception.UsesPairedSnr(settings.IncludeLowConfidence))
                group.Differences.Add(reception.SnrDifference);
        }

        return new Run(directory, analysis.Header.StartedAt, analysis.EndedAt, analysis.Complete,
            string.IsNullOrWhiteSpace(settings.SessionLabel) ? "Receive setup comparison" : settings.SessionLabel.Trim(),
            SetupName(settings.ReceiverA, "A"), SetupName(settings.ReceiverB, "B"), settings.ComparisonNotes,
            ReportAnalysisSettings.From(settings), series);

        RunSeries GetSeries(Tuning tuning)
        {
            var key = new BandMode(Radio.Band(tuning.DialHz), tuning.Mode);
            if (!series.TryGetValue(key, out var value))
                series.Add(key, value = new RunSeries());
            return value;
        }
    }

    private static async Task WriteAsync(TextWriter writer, string directory, IReadOnlyList<Run> runs, string styles,
        CancellationToken token)
    {
        var groups = runs.SelectMany(run => run.Series.Keys).Distinct().OrderBy(key => key.Band, StringComparer.Ordinal)
            .ThenBy(key => key.Mode, StringComparer.Ordinal).ToArray();
        await writer.WriteLineAsync($"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width,initial-scale=1">
              <title>Compare receive setup runs | WsjtxUtils.Compare</title>
              <style>
            {styles.TrimEnd()}
              </style>
            </head>
            <body class="run-comparison">
              <a class="skip-link" href="#comparison-content">Skip to comparison</a>
              <header>
                <div class="shell">
                  <h1>Compare receive setup runs</h1>
                  <p>Paired receive SNR differences · B − A</p>
                </div>
              </header>
              <main class="shell" id="comparison-content" tabindex="-1">
                <p>Each run is replayed using its original capture settings.</p>
                <p>Compare the run medians, then use each distribution to see how often individual SNR differences occurred. Zero marks equal SNR.</p>
            """.AsMemory(), token).ConfigureAwait(false);

        if (runs.Select(run => run.Rules).Distinct().Count() > 1)
            await writer.WriteLineAsync("""
                <p class="comparison-note">Capture analysis settings differ between these runs. Check the settings in each panel.</p>
                """.AsMemory(), token).ConfigureAwait(false);

        if (groups.Length == 0)
            await writer.WriteLineAsync("<p>No comparable listening time in these runs.</p>".AsMemory(), token).ConfigureAwait(false);
        else if (groups.Length > 1)
        {
            await writer.WriteLineAsync("""<nav class="comparison-nav" aria-label="Band and mode">""".AsMemory(), token).ConfigureAwait(false);
            for (var i = 0; i < groups.Length; i++)
                await writer.WriteLineAsync($"""<a href="#comparison-{i + 1}">{E(groups[i].Label)}</a>""".AsMemory(), token).ConfigureAwait(false);
            await writer.WriteLineAsync("</nav>".AsMemory(), token).ConfigureAwait(false);
        }
        for (var i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            // All runs in a band and mode share the same signed bin range, including any folded tails.
            long largest = 6;
            var series = new RunSeries?[runs.Count];
            var differences = new long[runs.Count][];
            for (var j = 0; j < runs.Count; j++)
            {
                runs[j].Series.TryGetValue(group, out series[j]);
                differences[j] = series[j]?.Differences.IntegralCounts() ?? [];
                for (var k = 0; k < differences[j].Length; k += 2)
                    largest = Math.Max(largest, Math.Abs(differences[j][k]));
            }
            var radius = (int)Math.Min(MaximumRadius, largest);
            var folded = largest > MaximumRadius;
            var panels = Math.Min(runs.Count, 3);
            await writer.WriteLineAsync($"""
                <section class="comparison-band" id="comparison-{i + 1}" aria-labelledby="comparison-heading-{i + 1}">
                  <h2 id="comparison-heading-{i + 1}">{E(group.Label)}</h2>
                  {(folded ? """<p class="run-coverage">The end bins group differences of 31 dB or more in either direction. Medians use the original values.</p>""" : "")}
                """.AsMemory(), token).ConfigureAwait(false);
            await WriteRepeatabilityAsync(writer, runs, series, token).ConfigureAwait(false);
            await writer.WriteLineAsync($"""<div class="run-panels" style="--panels:{panels}">""".AsMemory(), token).ConfigureAwait(false);
            for (var j = 0; j < runs.Count; j++)
                await WritePanelAsync(writer, directory, runs[j], series[j], differences[j], radius, folded, j + 1, i + 1, token)
                    .ConfigureAwait(false);
            await writer.WriteLineAsync("</div></section>".AsMemory(), token).ConfigureAwait(false);
        }
        await writer.WriteLineAsync($"""
            </main>
            {Footer}
            </body>
            </html>
            """.AsMemory(), token).ConfigureAwait(false);
    }

    private static async Task WriteRepeatabilityAsync(TextWriter writer, IReadOnlyList<Run> runs, RunSeries?[] series,
        CancellationToken token)
    {
        var stats = series.Select(group => group?.Differences.Measure() ?? default).ToArray();
        if (stats.All(value => value.Count == 0))
            return;
        var limit = Math.Max(1.0, Math.Ceiling(stats.Max(value => Math.Abs(value.Median))));
        var consistentLabels = runs.Select(run => (run.SetupA, run.SetupB)).Distinct().Count() == 1;
        await writer.WriteLineAsync($"""
            <figure class="repeatability">
              <figcaption><h3>Median SNR by run</h3>
                <p class="run-coverage">One point per run. The center line marks equal SNR. {(consistentLabels ? "" : "Setup labels or A/B assignments differ across runs. Check the setup names before comparing.")}</p>
              </figcaption>
              <div class="table-wrap" tabindex="0" role="region" aria-label="Run medians and decode coverage">
                <table aria-label="Run medians and decode coverage">
                  <thead>
                    <tr>
                      <th scope="col">Run</th>
                      <th scope="col" class="repeatability-median">Median B − A (dB)
                        <span class="repeatability-axis" aria-hidden="true">
                          <span>{SignedDelta(-limit)}</span><span>0</span><span>{SignedDelta(limit)}</span>
                        </span>
                      </th>
                      <th scope="col">SNR pairs</th>
                      <th scope="col">Comparable time</th>
                      <th scope="col">A only</th>
                      <th scope="col">B only</th>
                    </tr>
                  </thead>
                  <tbody>
            """.AsMemory(), token).ConfigureAwait(false);
        for (var i = 0; i < runs.Count; i++)
        {
            var group = series[i];
            var sample = stats[i];
            var time = group is null ? "—" : Duration(group.ComparableTime);
            var onlyA = group is null ? "—" : Count(group.Counts.OnlyA);
            var onlyB = group is null ? "—" : Count(group.Counts.OnlyB);
            var median = "—";
            var marker = "";
            if (sample.Count > 0)
            {
                median = SignedDelta(sample.Median);
                var position = ((sample.Median / limit + 1) / 2).ToString("0.####%", CultureInfo.InvariantCulture);
                marker = $"""<span class="repeatability-point" style="--point:{position}" aria-hidden="true"></span>""";
            }
            await writer.WriteLineAsync($"""
                <tr><th scope="row">Run {i + 1}</th>
                  <td><div class="repeatability-value"><span class="repeatability-track" aria-hidden="true">{marker}</span><span>{median}</span></div></td>
                  <td>{Count(sample.Count)}</td><td>{E(time)}</td><td>{onlyA}</td><td>{onlyB}</td></tr>
                """.AsMemory(), token).ConfigureAwait(false);
        }
        await writer.WriteLineAsync("</tbody></table></div></figure>".AsMemory(), token).ConfigureAwait(false);
    }

    private static async Task WritePanelAsync(TextWriter writer, string directory, Run run, RunSeries? series, long[] frequencies,
        int radius, bool folded, int runNumber, int groupNumber, CancellationToken token)
    {
        var counts = new int[2 * radius + 1];
        for (var i = 0; i < frequencies.Length; i += 2)
            counts[(int)Math.Clamp(frequencies[i], -radius, radius) + radius] += (int)frequencies[i + 1];
        var stats = series?.Differences.Measure() ?? default;
        var median = stats.Count == 0 ? "—" : SignedDelta(stats.Median) + " dB";
        var heading = $"run-{groupNumber}-{runNumber}";
        await writer.WriteLineAsync($"""
            <article class="run-panel" aria-labelledby="{heading}">
              <div>
                <p class="run-index">Run {runNumber} · {Utc(run.Started, "dd MMM yyyy HH:mm:ss")} UTC</p>
                <h3 id="{heading}">{E(run.Title)}</h3>
                <p class="run-setups"><span><b>A</b> {E(run.SetupA)}</span><span><b>B</b> {E(run.SetupB)}</span></p>
                {(!run.Complete ? """<p class="comparison-note">Capture has no shutdown marker.</p>""" : "")}
              </div>
              <div>
                <div class="run-median"><strong>{median}</strong><span>Median B − A</span></div>
                <p class="run-coverage">{E(Duration(series?.ComparableTime ?? TimeSpan.Zero))} comparable · {Count(stats.Count)} eligible {(stats.Count == 1 ? "pair" : "pairs")}</p>
              </div>
            """.AsMemory(), token).ConfigureAwait(false);
        if (series is null)
            await writer.WriteLineAsync("<p>No comparable time for this band and mode.</p>".AsMemory(), token).ConfigureAwait(false);
        else
            await writer.WriteLineAsync($"""
                <dl class="run-counts">
                  <div><dt>Both</dt><dd>{Count(series.Counts.Both)}</dd></div>
                  <div><dt>A only</dt><dd>{Count(series.Counts.OnlyA)}</dd></div>
                  <div><dt>B only</dt><dd>{Count(series.Counts.OnlyB)}</dd></div>
                </dl>
                """.AsMemory(), token).ConfigureAwait(false);
        await writer.WriteLineAsync("""<div class="run-evidence">""".AsMemory(), token).ConfigureAwait(false);
        if (stats.Count == 0)
            await writer.WriteLineAsync("<p class=\"run-empty\">No eligible paired SNR samples.</p>".AsMemory(), token).ConfigureAwait(false);
        else
        {
            await WriteDistributionAsync(writer, counts, stats, radius, folded, token).ConfigureAwait(false);
            await writer.WriteLineAsync($"""
                <p class="run-spread">Middle 80% of observed differences · {SignedDelta(stats.Lower)} to {SignedDelta(stats.Upper)} dB</p>
                """.AsMemory(), token).ConfigureAwait(false);
        }
        await writer.WriteLineAsync("</div><div>".AsMemory(), token).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(run.Notes))
            await writer.WriteLineAsync($"""<p class="run-notes"><strong>What changed</strong> · {E(run.Notes.Trim())}</p>""".AsMemory(), token)
                .ConfigureAwait(false);

        await writer.WriteLineAsync($"""
            <details class="run-method">
              <summary>Analysis settings</summary>
              <p>{(run.Rules.IncludeLowConfidence ? "Includes" : "Excludes")} flagged shared pairs from paired SNR.
                Frequency tolerance {run.Rules.Frequency} Hz · pairing window {Number(run.Rules.PairingSeconds)} s ·
                slot tolerance {Number(run.Rules.SlotSeconds)} s · receiver timeout {run.Rules.TimeoutSeconds} s.</p>
              <p>{Count(series?.Counts.FlaggedPairs ?? 0)} shared pairs flagged low confidence. Capture ended {Utc(run.Ended)} UTC.</p>
            </details>
            """.AsMemory(), token).ConfigureAwait(false);
        var report = Path.Combine(run.Directory, SessionReport.FileName);
        var relative = Path.GetRelativePath(directory, report);
        if (File.Exists(report) && !Path.IsPathRooted(relative))
        {
            var href = string.Join('/', relative.Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString));
            var notice = run.SavedReport switch
            {
                SavedReportSettings.Different => "The saved report uses different matching or confidence settings.",
                SavedReportSettings.Unknown => "The saved report’s matching and confidence settings could not be verified.",
                _ => ""
            };
            await writer.WriteLineAsync($"""
                <p class="run-link"><a href="{E(href)}">Open run {runNumber} session report</a></p>
                {(notice.Length == 0 ? "" : $"""<p class="comparison-note">{notice}</p>""")}
                """.AsMemory(), token).ConfigureAwait(false);
        }
        await writer.WriteLineAsync("</div></article>".AsMemory(), token).ConfigureAwait(false);
    }

    private static async Task WriteDistributionAsync(TextWriter writer, int[] counts, SignalMeasurement stats, int radius, bool folded,
        CancellationToken token)
    {
        await writer.WriteLineAsync($"""
            <figure class="run-distribution">
              <div class="run-plot" role="img" aria-label="Paired SNR distribution, B minus A in dB. {Count(stats.Count)} pairs. Median {SignedDelta(stats.Median)} dB. Exact counts follow in the table.">
                <div class="run-y" aria-hidden="true"><span>100%</span><span>75%</span><span>50%</span><span>25%</span><span>0%</span></div>
                <div class="run-bars" aria-hidden="true" style="--bins:{counts.Length}">
            """.AsMemory(), token).ConfigureAwait(false);
        for (var i = 0; i < counts.Length; i++)
        {
            var db = i - radius;
            var side = db < 0 ? "a" : db > 0 ? "b" : "tie";
            var pct = ((double)counts[i] / stats.Count).ToString("0.####%", CultureInfo.InvariantCulture);
            await writer.WriteLineAsync($"""<i class="{side}" style="height:{pct}"></i>""".AsMemory(), token).ConfigureAwait(false);
        }
        await writer.WriteLineAsync($"""
                </div>
                <div class="run-x" aria-hidden="true"><span>{BinLabel(-radius, radius, folded)}</span><span>0</span><span>{BinLabel(radius, radius, folded)}</span></div>
              </div>
              <figcaption>Paired difference (dB) · % of eligible pairs</figcaption>
            </figure>
            <details class="run-method">
              <summary>Exact distribution</summary>
              <div class="table-wrap" role="region" aria-label="Signed SNR distribution" tabindex="0">
                <table aria-label="Signed SNR distribution">
                  <thead>
                    <tr>
                      <th scope="col">B − A (dB)</th>
                      <th scope="col">Pairs</th>
                      <th scope="col">Share</th>
                    </tr>
                  </thead>
                  <tbody>
            """.AsMemory(), token).ConfigureAwait(false);
        for (var i = 0; i < counts.Length; i++)
        {
            var share = (double)counts[i] / stats.Count;
            var label = counts[i] > 0 && share < .0001 ? "&lt;0.01%" : share.ToString("0.##%", CultureInfo.InvariantCulture);
            await writer.WriteLineAsync($"""
                <tr><th scope="row">{BinLabel(i - radius, radius, folded)}</th><td>{Count(counts[i])}</td><td>{label}</td></tr>
                """.AsMemory(), token).ConfigureAwait(false);
        }
        await writer.WriteLineAsync("</tbody></table></div></details>".AsMemory(), token).ConfigureAwait(false);
    }

    private static string BinLabel(int db, int radius, bool folded) =>
        (folded && db == -radius ? "≤" : folded && db == radius ? "≥" : "") + SignedDelta(db);

    private static string SignedDelta(double value) => Signed(value).Replace('-', '−');

    private static string Count(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private sealed record Run(string Directory, DateTimeOffset Started, DateTimeOffset Ended, bool Complete,
        string Title, string SetupA, string SetupB, string Notes, ReportAnalysisSettings Rules,
        Dictionary<BandMode, RunSeries> Series, SavedReportSettings SavedReport = SavedReportSettings.Unknown);

    private readonly record struct BandMode(string Band, string Mode)
    {
        public string Label => $"{Band} / {Mode}";
    }

    private sealed class RunSeries
    {
        public TimeSpan ComparableTime { get; set; }
        public ReportCounts Counts;
        public SignalHistogram Differences { get; } = new();
    }
}
