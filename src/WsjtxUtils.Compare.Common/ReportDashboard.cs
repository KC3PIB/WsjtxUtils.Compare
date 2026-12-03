using System.Text.Json;

namespace WsjtxUtils.Compare.Common;

internal static class ReportDashboard
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task WriteAsync(TextWriter writer, ReportChartData data,
        CancellationToken cancellationToken)
    {
        if (data.Series.Length == 0)
            return;

        await writer.WriteLineAsync($"""
            <section id="analysis" aria-labelledby="analysis-heading" hidden>
              <div class="dashboard-heading">
                <p class="range-summary" id="overview-window"></p>
                <div class="filter">
                  <label class="visually-hidden" for="chart-band">Selected band and mode</label>
                  <select id="chart-band"></select>
                </div>
              </div>
              <div class="selected-result" aria-live="polite" aria-atomic="true">
                <div>
                  <h2 id="analysis-heading" class="finding"></h2>
                  <p id="series-median" class="coverage-finding"></p>
                </div>
                <div class="result-measure">
                  <p id="series-delta" class="result-value"></p>
                  <p class="result-label">Median paired SNR · B − A</p>
                  <p class="result-label"><span id="series-minutes"></span> comparable</p>
                </div>
              </div>
              <div id="coverage-results" class="coverage-results">
                <div class="coverage-strip" aria-hidden="true">
                  <span id="coverage-a" class="only-a"></span>
                  <span id="coverage-both" class="shared"></span>
                  <span id="coverage-b" class="only-b"></span>
                </div>
                <dl class="snapshot-metrics" aria-label="Decode coverage">
                  <div>
                    <dt><span id="coverage-label-a"></span> only</dt>
                    <dd id="series-onlyA"></dd>
                  </div>
                  <div>
                    <dt>Both setups</dt>
                    <dd id="series-both"></dd>
                  </div>
                  <div>
                    <dt><span id="coverage-label-b"></span> only</dt>
                    <dd id="series-onlyB"></dd>
                  </div>
                </dl>
              </div>
              <div class="overview-grid">
                <figure class="chart delta-chart">
                  <figcaption class="figure-heading">
                    <h3>How much did SNR differ?</h3>
                    <p><span id="series-samples"></span> SNR pairs<span id="snr-middle"></span></p>
                  </figcaption>
                  <canvas
                    id="delta"
                    role="img"
                    aria-label="Histogram of signed receive SNR differences, B minus A"
                    aria-describedby="delta-note snr-outcomes"
                    aria-details="chart-delta-data"
                  ></canvas>
                  <dl id="snr-outcomes" class="snr-outcomes" hidden>
                    <div>
                      <dt><span id="snr-label-a"></span> higher</dt>
                      <dd id="snr-a"></dd>
                    </div>
                    <div>
                      <dt>Tied</dt>
                      <dd id="snr-tie"></dd>
                    </div>
                    <div>
                      <dt><span id="snr-label-b"></span> higher</dt>
                      <dd id="snr-b"></dd>
                    </div>
                  </dl>
                  <p class="chart-note" id="delta-note"></p>
                  <p class="chart-note" id="flagged-summary" hidden><span id="series-confidence"></span> shared decodes flagged low confidence.</p>
                  <p class="chart-reading" id="delta-reading" role="status" aria-atomic="true"></p>
                  {DataDetails("delta", "Paired SNR differences")}
                </figure>
                <figure class="chart chart-wide" id="reception">
                  <figcaption>
                    <h3>Reception and receiver state</h3>
                    <p>Decode activity, paired SNR, and reported receiver state on the same UTC timeline.</p>
                  </figcaption>
                  <div class="timeline-selection" id="timeline-selection" tabindex="-1" role="group" aria-labelledby="timeline-slot" hidden>
                    <p id="timeline-slot"></p>
                    <a href="#station-decode-heading">Back to station decodes</a>
                  </div>
                  <div class="timeline-plot">
                    <canvas
                      id="timeline"
                      role="img"
                      aria-label="Decode counts, paired SNR, and receiver state lanes over time"
                      aria-describedby="timeline-note"
                      aria-details="chart-time-data chart-receiver-time-data"
                    ></canvas>
                    <div class="range-overlay" id="range-overlay" aria-hidden="true" hidden></div>
                  </div>
                  <form class="timeline-range" id="timeline-range" aria-labelledby="range-heading">
                    <p id="range-heading">Analyze a UTC range</p>
                    <div class="range-controls">
                      <div>
                        <label for="range-start">From (UTC)</label>
                        <select id="range-start"></select>
                      </div>
                      <div>
                        <label for="range-end">Until (UTC)</label>
                        <select id="range-end"></select>
                      </div>
                      <button type="submit">Apply range</button>
                      <button type="button" id="range-reset">Reset range</button>
                    </div>
                    <p class="range-instructions range-drag-hint">Drag across the decode bars to select whole bins.</p>
                    <p class="range-instructions" id="range-status" role="status"></p>
                  </form>
                  <ul class="plot-legend">
                    <li><i class="both" aria-hidden="true"></i>Both</li>
                    <li><i class="a-pattern" aria-hidden="true"></i>A only</li>
                    <li><i class="b-pattern" aria-hidden="true"></i>B only</li>
                    <li><i class="partial" aria-hidden="true"></i>Partly comparable bin</li>
                    <li><i class="gap" aria-hidden="true"></i>No comparable time</li>
                  </ul>
                  <ul class="plot-legend" aria-label="Receiver states">
                    <li><i class="lane-match" aria-hidden="true"></i>Matching selected tuning</li>
                    <li><i class="lane-other" aria-hidden="true"></i>Other or different tuning</li>
                    <li><i class="lane-tx" aria-hidden="true"></i>Transmitting</li>
                    <li><i class="lane-unavailable" aria-hidden="true"></i>Unavailable or unsupported</li>
                  </ul>
                  <p class="chart-note" id="timeline-note"></p>
                  <p class="chart-reading" id="timeline-reading" role="status" aria-atomic="true"></p>
                  {DataDetails("time", "Reception over time")}
                  {DataDetails("receiver-time", "Receiver state intervals", "View receiver intervals")}
                </figure>
              </div>
              <section id="diagnostics" aria-labelledby="diagnostics-heading">
                <h2 id="diagnostics-heading">Reception diagnostics</h2>
                <p class="chart-note">These charts use the full selected band and mode.</p>
                <div class="chart-grid">
                  <figure class="chart">
                    <figcaption>
                      <h3>Decode coverage by audio frequency</h3>
                      <p>Shared and exclusive decodes by offset from the dial frequency.</p>
                    </figcaption>
                    <canvas
                      id="passband"
                      role="img"
                      aria-label="Decode counts by audio offset in hertz"
                      aria-describedby="passband-note"
                      aria-details="chart-passband-data"
                    ></canvas>
                    {DecodeLegend}
                    <p class="chart-note" id="passband-note">Shared decodes are binned by the midpoint of A’s and B’s reported frequencies.</p>
                    <div id="passband-inspector" hidden>
                      <label for="passband-bin">Inspect a frequency range</label>
                      <select id="passband-bin"></select>
                      <p class="chart-reading" id="passband-reading" role="status" aria-atomic="true"></p>
                      <details id="passband-samples">
                        <summary>Sample decodes</summary>
                        <p class="chart-note">Up to four examples of each outcome in this frequency range.</p>
                        <div class="table-wrap" tabindex="0" role="region" aria-label="Sample decodes by audio frequency">
                          <table>
                            <thead>
                              <tr>
                                <th scope="col">UTC slot</th>
                                <th scope="col">Outcome</th>
                                <th scope="col">Message</th>
                              </tr>
                            </thead>
                            <tbody></tbody>
                          </table>
                        </div>
                      </details>
                    </div>
                    {DataDetails("passband", "Decode coverage by audio frequency")}
                  </figure>
                  <figure class="chart">
                    <figcaption>
                      <h3>Decode overlap by cycle</h3>
                      <p>See when shared and exclusive decodes arrived and when both receivers were listening but reported no decodes.</p>
                    </figcaption>
                    <canvas
                      id="cycles"
                      role="img"
                      aria-label="Decode counts and cycle availability over UTC time"
                      aria-describedby="cycles-note"
                      aria-details="chart-cycles-data"
                    ></canvas>
                    {DecodeLegend}
                    <ul class="plot-legend" aria-label="Cycle availability">
                      <li><i class="partial" aria-hidden="true"></i>Comparable cycles with zero decodes</li>
                      <li><i class="gap" aria-hidden="true"></i>No comparable cycle</li>
                    </ul>
                    <p class="chart-note" id="cycles-note"></p>
                    <p class="chart-reading" id="cycles-reading" role="status" aria-atomic="true"></p>
                    {DataDetails("cycles", "Decode overlap by cycle")}
                  </figure>
                  <figure class="chart chart-wide diagnostics-wide">
                    <figcaption>
                      <h3>Paired timing and frequency offsets</h3>
                      <p>Read each dot as the mean B − A. Vertical lines show the observed minimum and maximum in each UTC bin.</p>
                    </figcaption>
                    <canvas
                      id="offsets"
                      role="img"
                      aria-label="Paired timing differences in seconds and paired frequency differences in hertz over UTC time"
                      aria-describedby="offsets-note"
                      aria-details="chart-offsets-data"
                    ></canvas>
                    <p class="chart-note" id="offsets-note">Uses shared decodes, including pairs flagged low confidence. Timing uses the offsets reported by WSJT-X.</p>
                    <p class="chart-reading" id="offsets-reading" role="status" aria-atomic="true"></p>
                    {DataDetails("offsets", "Paired timing and frequency offsets")}
                  </figure>
                </div>
              </section>
              <section id="stations" class="stations" aria-labelledby="stations-heading">
                <h2 id="stations-heading">Where reception differed</h2>
                <p class="stations-window" id="paths-window" hidden>Direction and distance use the full selected band and mode.</p>
                <p class="stations-window" id="grid-coverage" hidden></p>
                <p class="stations-window" id="no-path-evidence" hidden>No usable paths for the selected band and mode.</p>
                <div class="chart-grid" id="geo-evidence">
                  <figure class="chart">
                    <figcaption>
                      <h3>Advantage by bearing</h3>
                      <p>Median SNR difference by compass sector for signals both receivers heard.</p>
                    </figcaption>
                    <canvas
                      id="bearing"
                      role="img"
                      aria-label="Compass rose of median paired SNR difference by bearing"
                      aria-describedby="bearing-note"
                      aria-details="chart-bearing-data"
                    ></canvas>
                    <ul class="plot-legend">
                      <li><i class="a" aria-hidden="true"></i>A stronger</li>
                      <li><i class="b" aria-hidden="true"></i>B stronger</li>
                      <li><i class="balance" aria-hidden="true"></i>Equal</li>
                    </ul>
                    <p class="chart-note" id="bearing-note"></p>
                    <p class="chart-reading" id="bearing-reading" role="status" aria-atomic="true"></p>
                    {DataDetails("bearing", "Advantage by bearing")}
                  </figure>
                  <figure class="chart">
                    <figcaption>
                      <h3>Advantage by distance</h3>
                      <p>Paired SNR difference from nearby signals through DX.</p>
                    </figcaption>
                    <canvas
                      id="distance"
                      role="img"
                      aria-label="Median and middle 80 percent of paired SNR differences by distance"
                      aria-describedby="distance-note"
                      aria-details="chart-distance-data"
                    ></canvas>
                    <ul class="plot-legend">
                      <li><i class="a" aria-hidden="true"></i>A stronger</li>
                      <li><i class="b" aria-hidden="true"></i>B stronger</li>
                      <li><i class="balance" aria-hidden="true"></i>Equal</li>
                    </ul>
                    <p class="chart-note" id="distance-note"></p>
                    <p class="chart-reading" id="distance-reading" role="status" aria-atomic="true"></p>
                    {DataDetails("distance", "Advantage by distance")}
                  </figure>
                </div>
                <details id="additional-plots" class="additional-plots">
                  <summary>Path coverage and paired signal detail</summary>
                  <div class="chart-grid">
                    <figure class="chart">
                      <figcaption>
                        <h3>Where signals were heard</h3>
                        <p>Your station is at the center. Rings show approximate distance in km.</p>
                      </figcaption>
                      <canvas
                        id="paths"
                        role="img"
                        aria-label="Station-centered chart of approximate distance, bearing, and decode density"
                        aria-describedby="paths-note"
                        aria-details="chart-paths-data"
                      ></canvas>
                      <ul class="plot-legend">
                        <li><i class="a" aria-hidden="true"></i>More A-only decodes</li>
                        <li><i class="b" aria-hidden="true"></i>More B-only decodes</li>
                        <li><i class="balance" aria-hidden="true"></i>Balanced</li>
                      </ul>
                      <p class="chart-note" id="paths-note"></p>
                      <p class="chart-reading" id="paths-reading" role="status" aria-atomic="true"></p>
                      {DataDetails("paths", "Where signals were heard")}
                    </figure>
                    <figure class="chart">
                      <figcaption>
                        <h3>Receive SNR on shared decodes</h3>
                        <p>Compares the signal-to-noise ratio reported by A and B for transmissions both decoded.</p>
                      </figcaption>
                      <canvas
                        id="scatter"
                        role="img"
                        aria-label="Scatter plot comparing local decode SNR from receivers A and B"
                        aria-describedby="scatter-note"
                        aria-details="chart-signals-data"
                      ></canvas>
                      <ul class="plot-legend">
                        <li><i class="a" aria-hidden="true"></i>A stronger</li>
                        <li><i class="b" aria-hidden="true"></i>B stronger</li>
                        <li><i class="balance" aria-hidden="true"></i>Equal</li>
                      </ul>
                      <p class="chart-note" id="scatter-note"></p>
                      <p class="chart-reading" id="scatter-reading" role="status" aria-atomic="true"></p>
                      {DataDetails("signals", "Receive SNR on shared decodes")}
                    </figure>
                  </div>
                </details>
                <h3>Stations</h3>
                <p class="stations-window" id="stations-window" hidden></p>
                <div class="station-controls">
                  <div>
                    <label for="station-search">Find a callsign</label>
                    <input type="search" id="station-search" autocomplete="off">
                  </div>
                  <div>
                    <label for="station-outcome">Decode outcome</label>
                    <select id="station-outcome">
                      <option value="all">All outcomes</option>
                      <option value="exclusive">A or B only</option>
                      <option value="onlyA">A only</option>
                      <option value="onlyB">B only</option>
                    </select>
                  </div>
                  <div id="station-path-control" hidden>
                    <label for="station-path">Path group</label>
                    <select id="station-path">
                      <option value="">All paths</option>
                    </select>
                  </div>
                </div>
                <p class="stations-window" id="station-path-note" hidden>Shows stations heard in this path group. The counts cover all paths for those stations in the selected time window.</p>
                <p id="station-results" role="status"></p>
                <p id="station-scroll-hint">Scroll the tables for more columns.</p>
                <div class="table-wrap" id="station-list" tabindex="0" role="region" aria-label="Station comparison">
                  <table aria-label="Station comparison">
                    <thead>
                      <tr>
                        <th scope="col">Callsign</th>
                        <th scope="col">Both</th>
                        <th scope="col">A only</th>
                        <th scope="col">B only</th>
                        <th scope="col">Median B − A</th>
                        <th scope="col">SNR pairs</th>
                      </tr>
                    </thead>
                    <tbody></tbody>
                  </table>
                </div>
                <div class="station-pages" id="station-pages" hidden>
                  <button type="button" id="station-prev">Previous stations</button>
                  <button type="button" id="station-next">Next stations</button>
                </div>
                <section id="station-decodes" class="station-decodes" aria-labelledby="station-decode-heading" hidden>
                  <h3 id="station-decode-heading" tabindex="-1"></h3>
                  <p id="station-decode-note"></p>
                  <div class="table-wrap" tabindex="0" role="region" aria-label="Station decodes">
                    <table aria-label="Station decodes">
                      <thead>
                        <tr>
                          <th scope="col">UTC slot</th>
                          <th scope="col">Outcome</th>
                          <th scope="col">A SNR</th>
                          <th scope="col">B SNR</th>
                          <th scope="col">Low confidence</th>
                          <th scope="col">B − A</th>
                          <th scope="col">Message</th>
                        </tr>
                      </thead>
                      <tbody></tbody>
                    </table>
                  </div>
                </section>
                {DataDetails("power", "WSPR reported transmitter power")}
              </section>
            </section>
            """.AsMemory(), cancellationToken).ConfigureAwait(false);

        // Keep the payload compact. The default JSON encoder escapes '<' before it enters a script element.
        await writer.WriteAsync("""<script id="chart-payload" type="application/json">""".AsMemory(), cancellationToken)
            .ConfigureAwait(false);
        await writer.WriteAsync(JsonSerializer.Serialize(data, Json).AsMemory(), cancellationToken).ConfigureAwait(false);
        await writer.WriteLineAsync("</script>\n<script>".AsMemory(), cancellationToken).ConfigureAwait(false);
        var script = await ReadAssetAsync("dashboard.js", cancellationToken).ConfigureAwait(false);
        await writer.WriteAsync(script.AsMemory(), cancellationToken).ConfigureAwait(false);
        await writer.WriteLineAsync("</script>".AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private const string DecodeLegend = """
        <ul class="plot-legend">
          <li><i class="both" aria-hidden="true"></i>Both</li>
          <li><i class="a-pattern" aria-hidden="true"></i>A only</li>
          <li><i class="b-pattern" aria-hidden="true"></i>B only</li>
        </ul>
        """;

    private static string DataDetails(string kind, string title, string action = "View data")
    {
        var summary = kind == "power" ? title : $"{action}<span class=\"visually-hidden\"> for {title}</span>";
        return $"""
            <details class="chart-data" id="chart-{kind}-data" data-chart-data="{kind}">
              <summary>{summary}</summary>
              <p class="no-chart-data" hidden>No qualifying observations for this chart.</p>
              <div class="table-wrap" tabindex="0" role="region" aria-label="{title} data" hidden>
                <table aria-label="{title} data"><thead></thead><tbody></tbody></table>
              </div>
            </details>
            """;
    }

    internal static async Task<string> ReadAssetAsync(string name, CancellationToken cancellationToken)
    {
        using var stream = typeof(ReportDashboard).Assembly
            .GetManifestResourceStream($"WsjtxUtils.Compare.Common.ReportAssets.{name}")
            ?? throw new InvalidOperationException($"Missing report resource {name}.");
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }
}
