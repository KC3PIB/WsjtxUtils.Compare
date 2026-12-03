using System.Globalization;
using System.Text.Json;
using CsvHelper;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WsjtxUtils.Compare.Common;
using WsjtxUtils.Compare.Common.Settings;
using WsjtxUtils.WsjtxMessages.Messages;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace WsjtxUtils.Compare.Tests;

[TestClass]
public sealed class SessionTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 2, 23, 59, 30, TimeSpan.Zero);

    [TestMethod]
    public void LiveCaptureDistinguishesQuietTrafficFromStaleTrafficAndMissingStatus()
    {
        var monitor = new CaptureMonitor(new CompareSettings());
        monitor.Observe(new SessionEvent(Start, "A", Status: TuningStatus("A")));
        monitor.Observe(new SessionEvent(Start, "B", Status: TuningStatus("B", "WSPR")));
        var quiet = monitor.Snapshot(Start.AddSeconds(60));
        Assert.IsTrue(quiet.A.Connected);
        Assert.IsTrue(quiet.A.Quiet);
        Assert.IsFalse(quiet.B.Quiet, "A WSPR slot takes two minutes.");

        var flagged = Decode("A", 0, -10);
        flagged.LowConfidence = true;
        monitor.Observe(new SessionEvent(Start.AddSeconds(61), "A", Decode: flagged));
        var recentlyDecoded = monitor.Snapshot(Start.AddSeconds(62));
        Assert.IsFalse(recentlyDecoded.A.Quiet);
        Assert.AreEqual(0L, recentlyDecoded.A.Decodes);

        var stale = monitor.Snapshot(Start.AddSeconds(91));
        Assert.IsFalse(stale.B.Connected);
        Assert.IsFalse(stale.B.Quiet);

        monitor.Observe(new SessionEvent(Start.AddSeconds(92), "B", Heartbeat: new Heartbeat { Id = "B" }));
        var reconnected = monitor.Snapshot(Start.AddSeconds(92));
        Assert.IsTrue(reconnected.B.Connected);
        Assert.IsNull(reconnected.B.Tuning);
        Assert.IsFalse(reconnected.B.Quiet);
    }

    [TestMethod]
    public void LiveHealthTracksComparableTimeAcrossTimeoutsAndQueuedWrites()
    {
        var monitor = new CaptureMonitor(new CompareSettings { ReceiverTimeoutSeconds = 10 });
        monitor.BeginCapture(Start, "capture", "endpoint", writtenAt: Start);
        monitor.Observe(new SessionEvent(Start.AddSeconds(1), "A", Status: TuningStatus("A")));
        monitor.Observe(new SessionEvent(Start.AddSeconds(2), "B", Status: TuningStatus("B")));

        var projected = monitor.Snapshot(Start.AddSeconds(20));
        Assert.AreEqual(TimeSpan.FromSeconds(9), projected.ComparableTime);
        Assert.AreEqual(1, projected.Gaps);

        // A read-ahead snapshot must not invalidate a packet still waiting to be written.
        monitor.Observe(new SessionEvent(Start.AddSeconds(8), "A"), Start.AddSeconds(21));
        var active = monitor.Snapshot(Start.AddSeconds(10));
        Assert.AreEqual(TimeSpan.FromSeconds(8), active.ComparableTime);
        Assert.AreEqual(0, active.Gaps);
        Assert.AreEqual(Start.AddSeconds(21), active.LastJournalWrite);
        monitor.Observe(new SessionEvent(Start.AddSeconds(13), "B", Status: TuningStatus("B")));
        monitor.BeginReport(Start.AddSeconds(15), Start.AddSeconds(22));

        var finished = monitor.Snapshot(Start.AddSeconds(99));
        Assert.AreEqual(TimeSpan.FromSeconds(12), finished.ComparableTime);
        Assert.AreEqual(1, finished.Gaps);
        Assert.AreEqual(Start.AddSeconds(22), finished.LastJournalWrite);
    }

    [TestMethod]
    public void LiveCaptureTracksReceiverActivityAndExpiresOldChartBuckets()
    {
        var monitor = new CaptureMonitor(new CompareSettings { ReceiverTimeoutSeconds = 10 });
        monitor.BeginCapture(Start, "test-session", "127.0.0.1:2237");
        monitor.Observe(new SessionEvent(Start, "A", Status: TuningStatus("A")));
        monitor.Observe(new SessionEvent(Start, "B", Status: TuningStatus("B", dialHz: 7_074_000)));
        monitor.Observe(new SessionEvent(Start.AddSeconds(1), "A", Decode: Decode("A", 0, -12)));
        monitor.Observe(new SessionEvent(Start.AddSeconds(2), "A", Decode: Decode("A", 0, -10), ConflictingEndpoint: true));
        monitor.Observe(new SessionEvent(Start.AddSeconds(2), "B", Decode: Decode("B", 0, -8, offAir: true)));
        monitor.Observe(new SessionEvent(Start.AddSeconds(3), "B", Closed: true));

        var live = monitor.Snapshot(Start.AddSeconds(4));
        Assert.AreEqual(1L, live.A.Decodes);
        Assert.AreEqual(1L, live.A.Conflicts);
        Assert.AreEqual(1, live.A.RecentDecodes[^1]);
        Assert.AreEqual(14_074_000UL, live.A.Tuning?.DialHz);
        Assert.IsFalse(live.B.Connected);
        Assert.IsNull(live.B.Tuning);
        Assert.AreEqual(0L, live.B.Decodes);

        var later = monitor.Snapshot(Start.AddMinutes(5));
        Assert.IsFalse(later.A.Connected);
        Assert.AreEqual(0, later.A.RecentDecodes.Sum());
        Assert.AreEqual(1L, later.A.Decodes);

        monitor.BeginReport(Start.AddSeconds(4));
        var reported = monitor.Snapshot(Start.AddMinutes(10));
        Assert.IsTrue(reported.Reporting);
        Assert.AreEqual(Start.AddSeconds(4), reported.Ended);
        Assert.AreEqual(1, reported.A.RecentDecodes[^1]);
    }

    [TestMethod]
    public void LiveMeasurementWaitsForNextSlotAfterTuningTransmitAndConfigurationChanges()
    {
        var monitor = new CaptureMonitor(new CompareSettings());
        monitor.BeginCapture(Start, "test-session", "127.0.0.1:2237");
        monitor.Observe(new SessionEvent(Start.AddSeconds(1), "A", Status: TuningStatus("A")));
        Assert.IsNull(monitor.Snapshot(Start.AddSeconds(1)).FirstFullSlotStart);
        monitor.Observe(new SessionEvent(Start.AddSeconds(2), "B", Status: TuningStatus("B")));
        monitor.Observe(new SessionEvent(Start.AddSeconds(14), "A", Status: TuningStatus("A")));
        Assert.AreEqual(Start.AddSeconds(15), monitor.Snapshot(Start.AddSeconds(14)).FirstFullSlotStart);

        monitor.Observe(new SessionEvent(Start.AddSeconds(16), "A", Status: TuningStatus("A", "FT4")));
        Assert.IsNull(monitor.Snapshot(Start.AddSeconds(16)).FirstFullSlotStart);
        monitor.Observe(new SessionEvent(Start.AddSeconds(17), "B", Status: TuningStatus("B", "FT4")));
        Assert.AreEqual(Start.AddSeconds(22.5), monitor.Snapshot(Start.AddSeconds(17)).FirstFullSlotStart);

        monitor.Observe(new SessionEvent(Start.AddSeconds(24), "B", Status: TuningStatus("B", "FT4", transmitting: true)));
        Assert.IsNull(monitor.Snapshot(Start.AddSeconds(24)).FirstFullSlotStart);
        monitor.Observe(new SessionEvent(Start.AddSeconds(25), "B", Status: TuningStatus("B", "FT4")));
        Assert.AreEqual(Start.AddSeconds(30), monitor.Snapshot(Start.AddSeconds(25)).FirstFullSlotStart);
        var changed = TuningStatus("B", "FT4");
        changed.ConfigurationName = "Alternate";
        monitor.Observe(new SessionEvent(Start.AddSeconds(31), "B", Status: changed));
        Assert.AreEqual(Start.AddSeconds(37.5), monitor.Snapshot(Start.AddSeconds(31)).FirstFullSlotStart);
    }

    [TestMethod]
    public void LiveMeasurementRequiresFreshStatusAfterTimeoutOrClose()
    {
        var monitor = new CaptureMonitor(new CompareSettings { ReceiverTimeoutSeconds = 10 });
        monitor.BeginCapture(Start, "test-session", "127.0.0.1:2237");
        monitor.Observe(new SessionEvent(Start, "A", Status: TuningStatus("A")));
        monitor.Observe(new SessionEvent(Start, "B", Status: TuningStatus("B")));
        Assert.AreEqual(Start, monitor.Snapshot(Start).FirstFullSlotStart);

        monitor.Observe(new SessionEvent(Start.AddSeconds(9), "A", Status: TuningStatus("A")));
        Assert.IsNull(monitor.Snapshot(Start.AddSeconds(10)).FirstFullSlotStart);
        monitor.Observe(new SessionEvent(Start.AddSeconds(11), "B", Heartbeat: new Heartbeat { Id = "B" }));
        Assert.IsNull(monitor.Snapshot(Start.AddSeconds(11)).FirstFullSlotStart);
        monitor.Observe(new SessionEvent(Start.AddSeconds(12), "B", Status: TuningStatus("B")));
        Assert.AreEqual(Start.AddSeconds(15), monitor.Snapshot(Start.AddSeconds(12)).FirstFullSlotStart);
        monitor.Observe(new SessionEvent(Start.AddSeconds(13), "B", Closed: true));
        Assert.IsNull(monitor.Snapshot(Start.AddSeconds(13)).FirstFullSlotStart);
        monitor.Observe(new SessionEvent(Start.AddSeconds(14), "B", Status: TuningStatus("B")));
        Assert.AreEqual(Start.AddSeconds(15), monitor.Snapshot(Start.AddSeconds(14)).FirstFullSlotStart);

        monitor.BeginReport(Start.AddSeconds(16));
        Assert.IsNull(monitor.Snapshot(Start.AddSeconds(16)).FirstFullSlotStart);
    }

    [TestMethod]
    public async Task ExportsSharedAndExclusiveDecodesWithComparisonContextAcrossMidnight()
    {
        var settings = new CompareSettings
        {
            SessionLabel = "<dipole> + vertical",
            StationGrid = "FN20",
            ComparisonNotes = "Changed the <filter>"
        };
        settings.ReceiverA.Antenna = "Dipole & tuner";
        settings.ReceiverB.Label = "Vertical";
        using var capture = new Capture(settings);
        capture.Tune(1);
        capture.Write(31, "A", Decode("A", 15, -15, "CQ  K1ABC  FN42 a1"));
        capture.Write(32, "B", Decode("B", 15, -12, "CQ K1ABC FN42"));
        capture.Write(33, "A", Decode("A", 30, -18, "CQ W1AW FN31"));
        capture.Finish(45);

        var analysis = await capture.ReadAsync();
        Assert.AreEqual(2, analysis.Receptions.Count);
        var pair = analysis.Receptions.Single(r => r.A is not null && r.B is not null);
        Assert.AreEqual(Start.AddSeconds(15), pair.A!.DecodeAt);
        Assert.AreEqual(Start.AddSeconds(15), pair.B!.Slot);
        Assert.AreEqual(3, pair.B.Source.Snr - pair.A.Source.Snr);
        Assert.AreEqual(1, analysis.Receptions.Count(r => r.B is null));
        Assert.AreEqual(Start.AddSeconds(30), analysis.Receptions.Single(r => r.B is null).A!.DecodeAt);

        await SessionReport.GenerateAsync(capture.Directory);
        var csvPath = Path.Combine(capture.Directory, SessionReport.CsvFileName);
        var lines = File.ReadAllBytes(csvPath);
        var (headers, rows) = ReadAnalysisCsv(capture.Directory);
        const string common = "SessionStartedUtc,SessionLabel,ReceiverGrid,AClientId,ASetup,BClientId,BSetup,SlotUtc,Band,Mode,Submode,PeriodSeconds,FastMode,DialFrequencyHz,Outcome,NormalizedMessage,TransmitterGrid,DistanceKm,InitialBearingDegrees,WsprTxPowerDbm,UsedForPairedSnr,SnrDeltaDb,TimingDeltaSeconds,FrequencyDeltaHz,ReceiptDeltaMilliseconds";
        const string observation = "DecodeUtc,ReceivedUtc,Message,TxCallsign,AddressedCallsign,TxGrid,Exchange,QsoState,SnrDb,TimingOffsetSeconds,DecodedFrequencyHz,AudioOffsetHz,LowConfidence,WsprDriftHz";
        CollectionAssert.AreEqual(common.Split(',').Concat(observation.Split(',').Select(name => "A" + name))
            .Concat(observation.Split(',').Select(name => "B" + name)).ToArray(), headers);
        Assert.HasCount(2, rows);
        Assert.AreEqual("Both", rows[0]["Outcome"]);
        Assert.AreEqual("2026-12-02T23:59:45.0000000Z", rows[0]["SlotUtc"]);
        Assert.AreEqual("2026-12-03T00:00:01.0000000Z", rows[0]["AReceivedUtc"]);
        Assert.AreEqual("CQ  K1ABC  FN42 a1", rows[0]["AMessage"]);
        Assert.AreEqual("CQ K1ABC FN42", rows[0]["NormalizedMessage"]);
        Assert.AreEqual("FN42", rows[0]["TransmitterGrid"]);
        Assert.AreEqual("FN20", rows[0]["ReceiverGrid"]);
        Assert.IsGreaterThan(0, double.Parse(rows[0]["DistanceKm"], CultureInfo.InvariantCulture));
        Assert.AreEqual("14074000", rows[0]["DialFrequencyHz"]);
        Assert.AreEqual("3", rows[0]["SnrDeltaDb"]);
        Assert.AreEqual("1000", rows[0]["ReceiptDeltaMilliseconds"]);
        Assert.AreEqual("true", rows[0]["UsedForPairedSnr"]);
        Assert.AreEqual("AOnly", rows[1]["Outcome"]);
        Assert.AreEqual("Vertical", rows[1]["BSetup"]);
        Assert.AreEqual("", rows[1]["BDecodeUtc"]);
        Assert.AreEqual("", rows[1]["BLowConfidence"]);
        Assert.AreEqual("", rows[1]["SnrDeltaDb"]);
        Assert.AreEqual("false", rows[1]["UsedForPairedSnr"]);
        var html = File.ReadAllText(Path.Combine(capture.Directory, SessionReport.FileName));
        StringAssert.Contains(html, "&lt;dipole&gt; + vertical");
        StringAssert.Contains(html, "<h2>What changed</h2><p>Changed the &lt;filter&gt;</p>");
        StringAssert.Contains(html, "<h3>Setup A <span>(A)</span></h3>");
        StringAssert.Contains(html, "href=\"receptions-v1.csv\" download>Download analysis CSV");
        StringAssert.Contains(html, "<dt>Antenna</dt><dd>Dipole &amp; tuner</dd>");
        StringAssert.Contains(html, "<h3>Vertical <span>(B)</span></h3>");
        Assert.IsFalse(html.Contains("<dt>Antenna</dt><dd>—</dd>", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("<dt>Feed line</dt>", StringComparison.Ordinal));
        StringAssert.Contains(html, "+3 dB");
        StringAssert.Contains(html, "Distance by band and mode");
        await SessionReport.GenerateAsync(capture.Directory);
        CollectionAssert.AreEqual(lines, File.ReadAllBytes(csvPath));
    }

    [TestMethod]
    public async Task AnalysisCsvPreservesQuotedTextAndLeavesUnknownTimingBlank()
    {
        const string label = "'Setup \"A\", first line\nsecond line";
        using var capture = new Capture(new CompareSettings { SessionLabel = label });
        capture.Tune(1);
        var a = Decode("A", 15, -14, "W1AW K1ABC -12");
        a.OffsetTimeSeconds = float.NaN;
        capture.Write(30, "A", a);
        capture.Write(31, "B", Decode("B", 15, -16, "W1AW K1ABC -12"));
        capture.Finish(45);

        await SessionReport.GenerateAsync(capture.Directory);
        var (_, rows) = ReadAnalysisCsv(capture.Directory);
        var row = rows.Single();
        Assert.AreEqual("'" + label, row["SessionLabel"]);
        Assert.AreEqual("-12", row["AExchange"]);
        Assert.AreEqual("", row["ATimingOffsetSeconds"]);
        Assert.AreEqual("0", row["BTimingOffsetSeconds"]);
        Assert.AreEqual("", row["TimingDeltaSeconds"]);
        Assert.AreEqual("true", row["UsedForPairedSnr"]);
    }

    [TestMethod]
    public async Task DiskBackedReportMatchesMemoryForLateDecodesAndWspr()
    {
        using var capture = new Capture(new CompareSettings { StationGrid = "FN20" });
        capture.Tune(1);
        capture.Write(30, "B", Decode("B", 30, -14, "CQ W1AW FN31"));
        capture.Write(31, "A", Decode("A", 15, -15, "CQ  K1ABC  FN42 a1"));
        capture.Write(31, "A", Decode("A", 15, -15, "CQ  K1ABC  FN42 a1"));
        capture.Write(32, "B", Decode("B", 15, -12, "CQ K1ABC FN42"));
        var flagged = Decode("A", 30, -18, "CQ W1AW FN31 ? a1");
        flagged.LowConfidence = true;
        capture.Write(33, "A", flagged);
        capture.Tune(46, "WSPR");
        capture.Tune(120, "WSPR");
        capture.Tune(200, "WSPR");
        capture.Write(272, "A", wspr: Beacon("A", 150, 14_075_500));
        capture.Write(273, "B", wspr: Beacon("B", 150, 14_075_519));
        capture.Finish(275);

        var paths = new[] { SessionReport.FileName, SessionReport.CsvFileName }
            .Select(name => Path.Combine(capture.Directory, name)).ToArray();
        await SessionReport.GenerateAsync(capture.Directory, null, long.MaxValue);
        var expected = paths.Select(File.ReadAllText).ToArray();

        await SessionReport.GenerateAsync(capture.Directory, null, 0);
        CollectionAssert.AreEqual(expected, paths.Select(File.ReadAllText).ToArray());
        var (_, rows) = ReadAnalysisCsv(capture.Directory);
        Assert.HasCount(3, rows);
        Assert.AreEqual("K1ABC", rows[0]["ATxCallsign"]);
        Assert.AreEqual("W1AW", rows[1]["ATxCallsign"]);
        Assert.AreEqual("true", rows[1]["ALowConfidence"]);
        Assert.AreEqual("false", rows[1]["UsedForPairedSnr"]);
        Assert.AreEqual("37", rows[2]["WsprTxPowerDbm"]);
        StringAssert.Contains(expected[0], "Duplicate observation");
    }

    [TestMethod]
    public async Task NeverReusesAnAmbiguousDecodeOrMatchesADifferentSlotOrPayload()
    {
        using var capture = new Capture();
        capture.Tune(1);
        capture.Write(30, "A", Decode("A", 15, -10, hz: 1200));
        capture.Write(30, "A", Decode("A", 15, -10, hz: 1200));
        capture.Write(31, "A", Decode("A", 15, -12, hz: 1220));
        capture.Write(32, "B", Decode("B", 15, -11, hz: 1210));
        capture.Write(33, "A", Decode("A", 15, -12, "CQ K1ABC FN31"));
        capture.Write(34, "B", Decode("B", 15, -12, "CQ K1ABC FN32"));
        capture.Write(35, "A", Decode("A", 30, -10));
        capture.Write(90, "B", Decode("B", 90, -11));
        capture.Finish(110);

        var analysis = await capture.ReadAsync();
        Assert.HasCount(4, analysis.Receptions);
        Assert.IsFalse(analysis.Receptions.Any(r => r.A is not null && r.B is not null));
        Assert.AreEqual(1, analysis.Session.Exclusions["Duplicate observation"]);
        Assert.AreEqual(3, analysis.Session.Exclusions["Ambiguous pairing"]);
    }

    [TestMethod]
    public async Task RequiresComparableStatusThroughTheEndOfTheSlot()
    {
        using var capture = new Capture(new CompareSettings { ReceiverTimeoutSeconds = 25 });
        capture.Tune(1);
        capture.Write(19, "B", status: TuningStatus("B", transmitting: true));
        capture.Write(24, "A", status: TuningStatus("A"));
        capture.Write(29, "B", status: TuningStatus("B"));
        capture.Write(30, "A", Decode("A", 15, -9));
        capture.Write(31, "B", Decode("B", 15, -9));
        capture.Write(34, "A", Decode("A", 30, -15, isNew: false));
        capture.Write(35, "A", Decode("A", 30, -14, offAir: true));
        capture.Write(41, "B", status: TuningStatus("B", dialHz: 7_074_000));
        capture.Write(42, "A", Decode("A", 30, -9));
        capture.Write(47, "B", status: TuningStatus("B"));
        capture.Write(64, "A", Decode("A", 60, -9));
        capture.Write(78, "A", Decode("A", 75, -11));
        capture.Write(79, "B", Decode("B", 75, -11));
        capture.Finish(100);

        var analysis = await capture.ReadAsync();
        Assert.IsEmpty(analysis.Receptions);
        Assert.AreEqual(5, analysis.Session.Exclusions["Receivers not comparable for the full transmission"]);
        Assert.AreEqual(1, analysis.Session.Exclusions["Missing status at start of transmission"]);
        Assert.AreEqual(1, analysis.Session.Exclusions["Historical replay"]);
        Assert.AreEqual(1, analysis.Session.Exclusions["Off-air WAV decode"]);
        Assert.IsTrue(analysis.Session.B.Changes.Any(c => c.At == Start.AddSeconds(72) && c.State.Description == "Timed out"));
    }

    [TestMethod]
    public async Task RecoversUncleanJournalsAndStillCountsACompleteSlot()
    {
        using var capture = new Capture();
        capture.Tune(1);
        capture.Write(30, "A", Decode("A", 15, -17));
        capture.Write(31, "B", Decode("B", 15, -18));
        capture.CloseWriter();
        File.AppendAllText(capture.JournalPath, "{\"at\":");
        var analysis = await capture.ReadAsync();
        Assert.IsFalse(analysis.Session.Complete);
        Assert.HasCount(1, analysis.Receptions);
        Assert.AreEqual(1, analysis.Session.Exclusions["Unreadable trailing journal record"]);
    }

    [TestMethod]
    public async Task ConflictingEndpointCannotChangeTuningAndCloseRequiresFreshStatus()
    {
        using var capture = new Capture();
        capture.Tune(1);
        capture.Write(19, "B", status: TuningStatus("B", dialHz: 7_074_000), conflict: true);
        capture.Write(30, "A", Decode("A", 15, -12));
        capture.Write(31, "B", Decode("B", 15, -14));
        capture.Write(32, "B", closed: true);
        capture.Write(34, "B", Decode("B", 30, -14));
        capture.Write(35, "A", Decode("A", 30, -14));
        capture.Write(59, "B", Decode("B", 45, -14));
        capture.Finish(60);

        var analysis = await capture.ReadAsync();
        Assert.HasCount(1, analysis.Receptions);
        Assert.AreEqual(1, analysis.Session.Exclusions["Conflicting receiver endpoint"]);
        Assert.AreEqual(1, analysis.Session.Exclusions["Receivers not comparable for the full transmission"]);
        Assert.AreEqual(1, analysis.Session.Exclusions["Decode belongs to an earlier receiver connection"]);
        Assert.AreEqual(1, analysis.Session.Exclusions["Missing status at start of transmission"]);
        Assert.IsTrue(analysis.Session.B.Changes.Any(c => c.State.Description == "Waiting for status"));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task ReconnectedReceiverCannotClaimAnEarlierConnectionsSlot(bool timeout, bool newEndpoint)
    {
        using var capture = new Capture(new CompareSettings { ReceiverTimeoutSeconds = 20 });
        capture.Tune(1);
        capture.Tune(16);
        capture.Write(29, "A", Decode("A", 15, -10));
        if (!timeout)
            capture.Write(30.1, "B", closed: true);
        var reconnectAt = timeout ? 37 : 31;
        var endpoint = newEndpoint ? "replacement-endpoint" : null;
        capture.Write(reconnectAt, "B", status: TuningStatus("B"), endpoint: endpoint);
        capture.Write(reconnectAt + 1, "B", Decode("B", 15, -10), endpoint: endpoint);
        capture.Finish(45);

        var analysis = await capture.ReadAsync();
        var only = analysis.Receptions.Single();
        Assert.IsNotNull(only.A);
        Assert.IsNull(only.B);
        Assert.AreEqual(1, analysis.Session.Exclusions["Decode belongs to an earlier receiver connection"]);
    }

    [TestMethod]
    public async Task LateDecodeCanUseEarlierTuningOnTheSameConnection()
    {
        using var capture = new Capture();
        capture.Tune(1);
        capture.Write(29, "A", Decode("A", 15, -10));
        capture.Write(30.1, "B", status: TuningStatus("B", dialHz: 7_074_000));
        capture.Write(31, "B", Decode("B", 15, -12));
        capture.Finish(45);

        var pair = (await capture.ReadAsync()).Receptions.Single();
        Assert.IsNotNull(pair.A);
        Assert.IsNotNull(pair.B);
    }

    [TestMethod]
    public async Task PairsFt4WithWholeSecondTimestampsAndWsprByAbsoluteFrequency()
    {
        using var capture = new Capture();
        capture.Tune(1, "FT4");
        capture.Write(16, "A", Decode("A", 7, -12, marker: "+"));
        capture.Write(17, "B", Decode("B", 8, -13, marker: "+"));
        capture.Tune(25, "WSPR");
        capture.Tune(100, "WSPR");
        var belowDial = Beacon("A", 30, 14_073_990);
        belowDial.FrequencyDriftHz = -2;
        capture.Write(151, "A", wspr: belowDial);
        capture.Write(152, "B", wspr: Beacon("B", 30, 14_074_009));
        capture.Finish(153);

        var analysis = await capture.ReadAsync();
        Assert.HasCount(2, analysis.Receptions);
        Assert.IsTrue(analysis.Receptions.All(r => r.A is not null && r.B is not null));
        Assert.AreEqual(Start.AddSeconds(7.5), analysis.Receptions[0].First.Slot);
        Assert.AreEqual("WSPR", analysis.Receptions[1].First.Tuning.Mode);
        Assert.AreEqual("37", analysis.Receptions[1].A!.ToQso().Report);
        var rows = analysis.Receptions.Select(r => new ReportRow(r, r.A?.ToQso(), r.B?.ToQso())).ToArray();
        var power = BuildCharts(analysis.Session, rows).Series.Single(s => s.Mode == "WSPR").Powers.Single();
        Assert.AreEqual(37, power.Dbm);
        Assert.AreEqual(1, power.Stats.Both);

        await SessionReport.GenerateAsync(capture.Directory);
        var (_, exported) = ReadAnalysisCsv(capture.Directory);
        Assert.AreEqual("2026-12-02T23:59:37.5000000Z", exported[0]["SlotUtc"]);
        Assert.AreEqual("2026-12-02T23:59:37.0000000Z", exported[0]["ADecodeUtc"]);
        Assert.AreEqual("2026-12-02T23:59:38.0000000Z", exported[0]["BDecodeUtc"]);
        Assert.AreEqual("14073990", exported[1]["ADecodedFrequencyHz"]);
        Assert.AreEqual("-10", exported[1]["AAudioOffsetHz"]);
        Assert.AreEqual("-2", exported[1]["AWsprDriftHz"]);
        Assert.AreEqual("19", exported[1]["FrequencyDeltaHz"]);
        Assert.AreEqual("37", exported[1]["WsprTxPowerDbm"]);
        Assert.AreEqual("", exported[1]["AMessage"]);
        Assert.AreEqual("K1ABC FN42 37", exported[1]["NormalizedMessage"]);
    }

    [TestMethod]
    public async Task BufferUsesReceiptAndTimestampsKeepTheirFractionalPrecision()
    {
        using var capture = new Capture(new CompareSettings
        {
            AmountOfSecondsInBufferWithNoMatchIsUncorrelated = 5,
            IsCorrelatedDecodeWiggleTimeInSeconds = 2
        });
        capture.Tune(1);
        capture.Write(30, "A", Decode("A", 15, -10));
        capture.Write(35.001, "B", Decode("B", 15, -10));
        capture.Write(43, "A", Decode("A", 32.1, -10));
        capture.Finish(48);
        var analysis = await capture.ReadAsync();
        Assert.HasCount(2, analysis.Receptions);
        Assert.IsFalse(analysis.Receptions.Any(r => r.A is not null && r.B is not null));
        Assert.AreEqual(1, analysis.Session.Exclusions["Decode time outside slot tolerance"]);
    }

    [TestMethod]
    public async Task MissingReceiverDoesNotBecomeAnExclusiveDecode()
    {
        using var capture = new Capture();
        capture.Write(1, "A", status: TuningStatus("A"));
        capture.Write(31, "A", Decode("A", 15, -13));
        capture.Finish(45);
        var analysis = await capture.ReadAsync();
        Assert.IsEmpty(analysis.Receptions);
        Assert.IsEmpty(analysis.Session.Listening);
        Assert.AreEqual(1, analysis.Session.Exclusions["Receivers not comparable for the full transmission"]);

        await SessionReport.GenerateAsync(capture.Directory);
        var html = await File.ReadAllTextAsync(Path.Combine(capture.Directory, SessionReport.FileName));
        var notice = html.IndexOf("No comparable listening time.", StringComparison.Ordinal);
        Assert.IsGreaterThan(-1, notice);
        Assert.IsLessThan(html.IndexOf("<section id=\"results\">", StringComparison.Ordinal), notice);
    }

    [TestMethod]
    public async Task ReanalysisUsesRequestedFiltersWithoutChangingTheJournal()
    {
        using var capture = new Capture(new CompareSettings { SignalFrequencyToleranceHz = 0 });
        capture.Tune(1);
        capture.Write(30, "A", Decode("A", 15, -12, hz: 1234));
        var low = Decode("B", 15, -14, hz: 1240);
        low.LowConfidence = true;
        capture.Write(31, "B", low);
        capture.Finish(60);
        var before = File.ReadAllText(capture.JournalPath);
        var original = await capture.ReadAsync();
        Assert.AreEqual(0, original.Session.Header.Settings.SignalFrequencyToleranceHz);
        Assert.AreEqual(1, original.Session.Exclusions["Unpaired low-confidence decode"]);

        var options = new ReportOptions { IncludeLowConfidence = true, SignalFrequencyToleranceHz = 10 };
        var result = await capture.ReadAsync(options);
        var pair = result.Receptions.Single();
        Assert.IsNotNull(pair.A);
        Assert.IsNotNull(pair.B);
        await SessionReport.GenerateAsync(capture.Directory, options);
        Assert.AreEqual(before, File.ReadAllText(capture.JournalPath));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task MatchedLowConfidenceDecodesCountAsSharedWithConfigurableSnr(bool bothFlagged, bool includeInSnr)
    {
        using var capture = new Capture(new CompareSettings { StationGrid = "FN20", IncludeLowConfidence = includeInSnr });
        capture.Tune(1);
        var lowB = Decode("B", 15, -12, "CQ K1ABC FN42 ? a8");
        lowB.LowConfidence = true;
        var firstA = Decode("A", 15, -18);
        firstA.LowConfidence = bothFlagged;
        capture.Write(30, "A", firstA);
        capture.Write(31, "B", lowB);
        var unpaired = Decode("B", 15, -21, "CQ W1AW FN31");
        unpaired.LowConfidence = true;
        capture.Write(32, "B", unpaired);
        capture.Write(45, "A", Decode("A", 30, -18));
        capture.Write(46, "B", Decode("B", 30, -18));
        capture.Finish(60);

        var result = await capture.ReadAsync();
        var rows = result.Receptions.Select(r => new ReportRow(r, r.A?.ToQso(), r.B?.ToQso())).ToArray();
        var report = new ReportAggregates(result.Session, CancellationToken.None);
        foreach (var row in rows)
            report.Add(row);
        var counts = report.Total.Summarize();
        Assert.AreEqual(2, counts.Both);
        Assert.AreEqual(1, counts.FlaggedPairs);
        Assert.AreEqual(0, report.FlaggedOnAOnly);
        Assert.AreEqual(bothFlagged ? 0 : 1, report.FlaggedOnBOnly);
        Assert.AreEqual(0, counts.OnlyA);
        Assert.AreEqual(includeInSnr ? 1 : 0, counts.OnlyB);
        Assert.AreEqual(includeInSnr ? 0 : 1, result.Session.Exclusions.GetValueOrDefault("Unpaired low-confidence decode"));

        var series = report.Charts.Finish(CancellationToken.None).Series.Single();
        Assert.AreEqual(1, series.Time.Sum(bin => bin.FlaggedPairs));
        Assert.AreEqual(includeInSnr ? 2 : 1, series.Signals.Sum(cell => cell.Count));
        CollectionAssert.AreEqual(includeInSnr ? new long[] { 6, 1 } : [], series.Time[1].DeltaCounts);
        Assert.AreEqual(includeInSnr ? 3d : 0d, series.MedianDelta);
        Assert.AreEqual(includeInSnr ? 2 : 1, series.Distances.Sum(bucket => bucket.Measurement.Count));
        Assert.AreEqual(includeInSnr ? 2 : 1, report.Measurements.Summarize().PairedSnr.Count);
        var station = series.Stations.Single(s => s.Callsign == "K1ABC");
        Assert.AreEqual(includeInSnr ? 2 : 1, station.SnrPairs);
        Assert.AreEqual(includeInSnr ? 3d : 0d, station.Median);
        var flaggedDecode = station.Decodes.Single(d => d.LowB);
        Assert.AreEqual(bothFlagged, flaggedDecode.LowA);
        Assert.AreEqual(includeInSnr, flaggedDecode.Measured);
        Assert.AreEqual(-12, flaggedDecode.SnrB);
        Assert.IsTrue(rows.Single(row => row.FlaggedPair).B!.Source.LowConfidence);

        await SessionReport.GenerateAsync(capture.Directory);
        var (_, exported) = ReadAnalysisCsv(capture.Directory);
        var flagged = exported.Single(row => row["BMessage"] == lowB.Message);
        Assert.AreEqual("Both", flagged["Outcome"]);
        Assert.AreEqual("6", flagged["SnrDeltaDb"]);
        Assert.AreEqual(includeInSnr ? "true" : "false", flagged["UsedForPairedSnr"]);
    }

    [TestMethod]
    public async Task LowConfidenceCandidateDoesNotMakeNormalConfidencePairAmbiguous()
    {
        using var capture = new Capture();
        capture.Tune(1);
        capture.Write(29, "A", Decode("A", 15, -16));
        var lowB = Decode("B", 15, -19, "CQ K1ABC FN42 ? a1");
        lowB.LowConfidence = true;
        capture.Write(30, "B", lowB);
        capture.Write(31, "B", Decode("B", 15, -16));
        capture.Finish(45);

        var result = await capture.ReadAsync();
        var pair = result.Receptions.Single();
        Assert.IsNotNull(pair.A);
        Assert.IsNotNull(pair.B);
        Assert.IsFalse(pair.B.Source.LowConfidence);
        Assert.AreEqual(1, result.Session.Exclusions["Unpaired low-confidence decode"]);
        Assert.IsFalse(result.Session.Exclusions.ContainsKey("Ambiguous pairing"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedReportPublicationRestoresThePreviousGeneration(bool hasPreviousExport)
    {
        using var capture = new Capture();
        capture.Tune(1);
        capture.Write(30, "A", Decode("A", 15, -12));
        capture.Write(31, "B", Decode("B", 15, -14, hz: 1250));
        capture.Finish(45);

        var csvPath = Path.Combine(capture.Directory, SessionReport.CsvFileName);
        var blocked = Path.Combine(capture.Directory, SessionReport.FileName);
        var journal = File.ReadAllBytes(capture.JournalPath);
        byte[]? originalCsv = null;
        byte[]? originalReport = null;
        if (hasPreviousExport)
        {
            await SessionReport.GenerateAsync(capture.Directory);
            originalCsv = File.ReadAllBytes(csvPath);
            originalReport = File.ReadAllBytes(blocked);
            File.Move(blocked, blocked + ".backup");
        }
        Directory.CreateDirectory(blocked);

        var failure = await Assert.ThrowsAsync<Exception>(() =>
            SessionReport.GenerateAsync(capture.Directory, new ReportOptions { SignalFrequencyToleranceHz = 0 }));
        Assert.IsTrue(failure is IOException or UnauthorizedAccessException, failure.ToString());
        if (hasPreviousExport)
        {
            CollectionAssert.AreEqual(originalCsv!, File.ReadAllBytes(csvPath));
            CollectionAssert.AreEqual(originalReport!, File.ReadAllBytes(blocked + ".backup"));
        }
        else
        {
            Assert.IsFalse(File.Exists(csvPath));
            Assert.IsFalse(File.Exists(blocked));
        }
        CollectionAssert.AreEqual(journal, File.ReadAllBytes(capture.JournalPath));
        Assert.IsEmpty(Directory.GetDirectories(capture.Directory, ".report-*"));
    }

    [TestMethod]
    public async Task JournalWritesCompleteUtf8RecordsBeforeDisposal()
    {
        var directory = Directory.CreateTempSubdirectory("compare-utf8-journal-");
        try
        {
            var path = Path.Combine(directory.FullName, SessionJournal.FileName);
            await using var journal = await SessionJournal.CreateAsync(path, new SessionHeader(1, Start, new CompareSettings()));
            var text = new string('é', 1_500);
            await journal.WriteAsync(new SessionEvent(Start.AddSeconds(1), "A", Decode: Decode("A", 1, -12, text)));
            await journal.WriteAsync(new SessionEvent(Start.AddSeconds(2), Ended: true));

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            Assert.IsNotNull(JsonSerializer.Deserialize<SessionHeader>((await reader.ReadLineAsync())!, SessionJournal.Json));
            var decode = JsonSerializer.Deserialize<SessionEvent>((await reader.ReadLineAsync())!, SessionJournal.Json);
            Assert.AreEqual(text, decode!.Decode!.Message);
            var end = JsonSerializer.Deserialize<SessionEvent>((await reader.ReadLineAsync())!, SessionJournal.Json);
            Assert.IsTrue(end!.Ended);
            Assert.IsNull(await reader.ReadLineAsync());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void NormalizationReusesCanonicalTextAndPreservesUnicodeFallback()
    {
        var canonical = new string("CQ K1ABC FN42".AsSpan());
        Assert.AreSame(canonical, Radio.NormalizeDecode(Decode("A", 0, 0, canonical)));
        Assert.AreEqual("CQ É1ABC FN42", Radio.NormalizeDecode(Decode("A", 0, 0, " cq	É1abc  fn42 a1 ")));
    }

    [TestMethod]
    public async Task CancelingBetweenCsvRowsSurfacesOperationCanceled()
    {
        var directory = Directory.CreateTempSubdirectory("compare-csv-cancel-");
        try
        {
            using var cancel = new CancellationTokenSource();
            var path = Path.Combine(directory.FullName, "test.csv");
            await using var csv = new ReportCsv(path, new SessionHeader(1, Start, new CompareSettings()), "");
            await csv.WriteHeaderAsync(cancel.Token);
            var observation = new Observation(true, Start, Start, Start, new Tuning(14_074_000, "FT8", "", 15, false),
                "CQ K1ABC FN42", 14_075_234, Decode("A", 0, -12), null);
            var row = new ReportRow(new Reception(observation, null), observation.ToQso(), null);
            await csv.WriteAsync(row, false, null, cancel.Token);
            cancel.Cancel();
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => csv.WriteAsync(row, false, null, cancel.Token).AsTask());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task CancellationBeforePublicationKeepsTheExistingExports()
    {
        var directory = Directory.CreateTempSubdirectory("compare-publish-test-");
        try
        {
            using var cancel = new CancellationTokenSource();
            string[] names = ["first.csv", "report.html"];
            foreach (var name in names)
                await File.WriteAllTextAsync(Path.Combine(directory.FullName, name), $"previous {name}");

            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
                ReportPublisher.PublishAsync(directory.FullName, names, WriteFilesAsync, cancel.Token));
            foreach (var name in names)
                Assert.AreEqual($"previous {name}", File.ReadAllText(Path.Combine(directory.FullName, name)));
            Assert.IsEmpty(directory.GetDirectories(".report-*"));

            async Task WriteFilesAsync(string stagingDirectory)
            {
                foreach (var name in names)
                    await File.WriteAllTextAsync(Path.Combine(stagingDirectory, name), $"new {name}");
                cancel.Cancel();
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task DashboardKeepsBandModeCountsAndPairedGeographySeparate()
    {
        using var capture = new Capture(new CompareSettings { StationGrid = "FN20" });
        capture.Tune(1);
        capture.Write(30, "A", Decode("A", 15, -18, "CQ G4ABC IO91"));
        capture.Write(31, "B", Decode("B", 15, -14, "CQ G4ABC IO91"));
        capture.Write(32, "A", Decode("A", 15, -21, "CQ W1AW FN31"));
        capture.Write(40, "A", status: TuningStatus("A", "FT4", dialHz: 7_047_500));
        capture.Write(41, "B", status: TuningStatus("B", "FT4", dialHz: 7_047_500));
        capture.Write(67, "B", Decode("B", 60, -19, "CQ K2ABC FN20", marker: "+"));
        capture.Finish(75);

        var analysis = await capture.ReadAsync();
        var rows = analysis.Receptions.Select(r => new ReportRow(r, r.A?.ToQso(), r.B?.ToQso())).ToArray();
        var data = BuildCharts(analysis.Session, rows);
        var twenty = data.Series.Single(s => s.Band == "20 m" && s.Mode == "FT8");
        var forty = data.Series.Single(s => s.Band == "40 m" && s.Mode == "FT4");

        Assert.AreEqual(2, twenty.Total);
        Assert.AreEqual(2, twenty.Located);
        Assert.AreEqual(4d, twenty.MedianDelta!.Value);
        Assert.AreEqual(new PairOutcomes(0, 0, 1), twenty.Outcomes);
        Assert.AreEqual(new DeltaBin(4, 4, 1), twenty.Deltas.Single(bin => bin.Count > 0));
        var retune = data.ReceiverIntervals.Single(interval => interval.Reason == "Dial frequencies differ");
        Assert.IsFalse(retune.Comparable);
        Assert.AreEqual(1000d, retune.Until - retune.From);
        Assert.AreEqual("40 m", retune.A.Band);
        Assert.AreEqual("20 m", retune.B.Band);
        Assert.AreEqual(new SignalCell(-18, -14, 1), twenty.Signals.Single());
        Assert.AreEqual(1, twenty.Bearings.Sum(x => x.Measurement.Count));
        Assert.AreEqual(1, twenty.Distances.Sum(x => x.OnlyA));
        Assert.IsTrue(twenty.Time.Any(x => x is { Both: 1, OnlyA: 1, Median: 4 }));
        Assert.AreEqual(1, forty.Total);
        Assert.IsNull(forty.MedianDelta);
        Assert.IsEmpty(forty.Signals);
        Assert.AreEqual(1, forty.Distances[0].OnlyB);
        Assert.AreEqual(0d, forty.Paths.Single().Km);
        Assert.AreEqual(1, twenty.Stations.Single(s => s.Callsign == "W1AW").OnlyA);
        var atOrigin = forty.Stations.Single(s => s.Callsign == "K2ABC");
        Assert.AreEqual(1, atOrigin.OnlyB);
        Assert.AreEqual(0, atOrigin.Time.Single().BearingMask);
        Assert.AreEqual(1, atOrigin.Time.Single().DistanceMask);
        var path = Maidenhead.Path("FN20", "IO91")!.Value;
        var remote = twenty.Stations.Single(s => s.Callsign == "G4ABC").Time.Single();
        Assert.AreEqual(1 << ReportAggregates.BearingBin(path.Bearing!.Value), remote.BearingMask);
        Assert.AreEqual(1 << ReportAggregates.DistanceBin(path.Km), remote.DistanceMask);

        await SessionReport.GenerateAsync(capture.Directory);
        var html = await File.ReadAllTextAsync(Path.Combine(capture.Directory, SessionReport.FileName));
        StringAssert.Contains(html, "Advantage by bearing");
        StringAssert.Contains(html, "id=\"chart-payload\"");
        StringAssert.Contains(html, "aria-labelledby=\"stations-heading\"");
        StringAssert.Contains(html, "id=\"timeline-selection\"");
        StringAssert.Contains(html, "id=\"timeline-range\"");
        StringAssert.Contains(html, "id=\"range-status\" role=\"status\"");
        StringAssert.Contains(html, "data.series");
        StringAssert.Contains(html, "Selected band and mode");
        StringAssert.Contains(html, "How much did SNR differ?");
        StringAssert.Contains(html, "Where reception differed");
        StringAssert.Contains(html, """<footer class="report-footer">""");
        StringAssert.Contains(html, "Created with <a href=\"https://github.com/KC3PIB/WsjtxUtils.Compare\"");
        StringAssert.Contains(html, "Entire session");
        StringAssert.Contains(html, "Partly comparable");
        StringAssert.Contains(html, "id=\"chart-delta-data\"");
        StringAssert.Contains(html, "id=\"chart-receiver-time-data\"");
        StringAssert.Contains(html, "href=\"#report-content\">Skip to report content");
        StringAssert.Contains(html, "aria-details=\"chart-bearing-data\"");
        StringAssert.Contains(html, "id=\"chart-bearing-data\"");
        StringAssert.Contains(html, "id=\"bearing-reading\" role=\"status\"");
        StringAssert.Contains(html, "View data<span class=\"visually-hidden\"> for Advantage by bearing");
    }

    [TestMethod]
    public async Task ReportDiagnosticsSeparateQuietCyclesFromGapsAndKeepFlaggedPairs()
    {
        using var capture = new Capture();
        capture.Tune(1);
        var a = Decode("A", 15, -12, hz: 492);
        a.OffsetTimeSeconds = 0.25f;
        var b = Decode("B", 15, -15, hz: 510);
        b.OffsetTimeSeconds = 0.5f;
        b.LowConfidence = true;
        capture.Write(29, "A", a);
        capture.Write(30, "B", b);
        capture.Write(46, "B", status: TuningStatus("B", transmitting: true));
        capture.Write(60, "B", status: TuningStatus("B"));
        capture.Write(74, "B", Decode("B", 60, -19, hz: 1600));
        capture.Finish(75);

        var analysis = await capture.ReadAsync();
        var rows = analysis.Receptions.Select(r => new ReportRow(r, r.A?.ToQso(), r.B?.ToQso())).ToArray();
        var diagnostics = BuildCharts(analysis.Session, rows).Series.Single().Diagnostics;

        Assert.IsTrue(diagnostics.OneCyclePerBin);
        Assert.AreEqual(15_000L, diagnostics.BinMilliseconds);
        Assert.AreEqual(3, diagnostics.Time.Sum(bin => bin.ComparableCycles));
        Assert.AreEqual(2, diagnostics.Time.Sum(bin => bin.ActiveCycles));
        Assert.AreEqual(1, diagnostics.Time[2].ComparableCycles);
        Assert.AreEqual(0, diagnostics.Time[2].ActiveCycles);
        Assert.AreEqual(0, diagnostics.Time[3].ComparableCycles);
        Assert.AreEqual(new OffsetSummary(1, .25, .25, .25), diagnostics.Time[1].Timing);
        Assert.AreEqual(new OffsetSummary(1, 18, 18, 18), diagnostics.Time[1].Frequency);

        var shared = diagnostics.Passband.Single(bin => bin.Both == 1);
        Assert.AreEqual(500, shared.From);
        Assert.AreEqual(1000, shared.Until);
        Assert.IsTrue(shared.Examples.Single().LowB);
        Assert.AreEqual(1500, diagnostics.Passband.Single(bin => bin.OnlyB == 1).From);
        Assert.IsTrue(diagnostics.Passband.Any(bin => bin.From == 1000 && bin.Examples.Length == 0));

        await SessionReport.GenerateAsync(capture.Directory);
        var html = await File.ReadAllTextAsync(Path.Combine(capture.Directory, SessionReport.FileName));
        StringAssert.Contains(html, "aria-details=\"chart-passband-data\"");
        StringAssert.Contains(html, "aria-details=\"chart-cycles-data\"");
        StringAssert.Contains(html, "aria-details=\"chart-offsets-data\"");
    }

    [TestMethod]
    public async Task LongQuietCaptureGroupsCyclesWithoutLosingEmptyCycles()
    {
        using var capture = new Capture();
        for (var second = 0; second < 3600; second += 60)
            capture.Tune(second);
        capture.Finish(3600);
        var analysis = await capture.ReadAsync();
        var diagnostics = BuildCharts(analysis.Session, []).Series.Single().Diagnostics;

        Assert.IsFalse(diagnostics.OneCyclePerBin);
        Assert.AreEqual(240, diagnostics.Time.Sum(bin => bin.ComparableCycles));
        Assert.AreEqual(0, diagnostics.Time.Sum(bin => bin.ActiveCycles));
        Assert.AreEqual(0, diagnostics.Passband.Length);
    }

    [TestMethod]
    public async Task RunComparisonNormalizesPairedBinsAndSeparatesBandModes()
    {
        using var baseline = new Capture(new CompareSettings { SessionLabel = "Same <feed>" });
        baseline.Tune(1);
        baseline.Write(29, "A", Decode("A", 15, -15));
        baseline.Write(30, "B", Decode("B", 15, -15));
        var flagged = Decode("B", 30, -20);
        flagged.LowConfidence = true;
        baseline.Write(44, "A", Decode("A", 30, -13));
        baseline.Write(45, "B", flagged);
        baseline.Finish(48);

        using var repeat = new Capture(new CompareSettings { SessionLabel = "Repeat", ComparisonNotes = "Different filters & gain" });
        repeat.Tune(1);
        repeat.Write(29, "A", Decode("A", 15, 10));
        repeat.Write(30, "B", Decode("B", 15, -32));
        repeat.Write(44, "A", Decode("A", 30, -16));
        repeat.Write(45, "B", Decode("B", 30, -12));
        repeat.Write(46, "A", status: TuningStatus("A", dialHz: 7_074_000));
        repeat.Write(47, "B", status: TuningStatus("B", dialHz: 7_074_000));
        repeat.Write(74, "A", Decode("A", 60, -10));
        repeat.Write(75, "B", Decode("B", 60, -8));
        repeat.Finish(78);

        var original = await File.ReadAllTextAsync(baseline.JournalPath);
        var output = Path.Combine(baseline.Directory, "runs.html");
        await RunComparisonReport.GenerateAsync(output, [baseline.Directory, repeat.Directory]);
        var html = await File.ReadAllTextAsync(output);

        StringAssert.Contains(html, "Same &lt;feed&gt;");
        StringAssert.Contains(html, "Different filters &amp; gain");
        StringAssert.Contains(html, "20 m / FT8");
        StringAssert.Contains(html, "40 m / FT8");
        StringAssert.Contains(html, "No comparable time for this band and mode.");
        StringAssert.Contains(html, "47 s comparable · 1 eligible pair");
        StringAssert.Contains(html, "<tr><th scope=\"row\">≤−31</th><td>1</td><td>50%</td></tr>");
        StringAssert.Contains(html, "<tr><th scope=\"row\">+4</th><td>1</td><td>50%</td></tr>");
        StringAssert.Contains(html, "<strong>−19 dB</strong>");
        StringAssert.Contains(html, "Median SNR by run");
        StringAssert.Contains(html, """<footer class="report-footer">""");
        StringAssert.Contains(html, "Created with <a href=\"https://github.com/KC3PIB/WsjtxUtils.Compare\"");
        StringAssert.Contains(html, "style=\"--point:0%\"");
        StringAssert.Contains(html, "style=\"--point:50%\"");
        Assert.AreEqual(original, await File.ReadAllTextAsync(baseline.JournalPath));
        Assert.IsFalse(File.Exists(Path.Combine(baseline.Directory, SessionReport.FileName)));
        Assert.IsFalse(File.Exists(Path.Combine(repeat.Directory, SessionReport.FileName)));
    }

    [TestMethod]
    public async Task CompareCannotOverwriteAnUnlistedSessionReport()
    {
        using var first = new Capture();
        using var second = new Capture();
        using var destination = new Capture();
        first.Finish(20);
        second.Finish(20);
        destination.Finish(20);
        await SessionReport.GenerateAsync(destination.Directory);
        var path = Path.Combine(destination.Directory, SessionReport.FileName);
        var previous = await File.ReadAllBytesAsync(path);

        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            RunComparisonReport.GenerateAsync(path, [first.Directory, second.Directory]));

        CollectionAssert.AreEqual(previous, await File.ReadAllBytesAsync(path));
    }

    [TestMethod]
    public async Task ComparisonLabelsSavedReportsWithDifferentOrUnverifiedSettings()
    {
        using var first = new Capture();
        using var second = new Capture();
        first.Tune(1);
        first.Write(29, "A", Decode("A", 15, -15, hz: 1200));
        first.Write(30, "B", Decode("B", 15, -12, hz: 1210));
        first.Finish(45);
        second.Tune(1);
        second.Finish(45);
        await SessionReport.GenerateAsync(first.Directory, new ReportOptions { SignalFrequencyToleranceHz = 0 });
        var legacy = Path.Combine(second.Directory, SessionReport.FileName);
        await File.WriteAllTextAsync(legacy, "<html><head><title>Old report</title></head></html>");

        var output = Path.Combine(first.Directory, "runs.html");
        await RunComparisonReport.GenerateAsync(output, [first.Directory, second.Directory]);
        var html = await File.ReadAllTextAsync(output);
        StringAssert.Contains(html, "1 eligible pair");
        StringAssert.Contains(html, "Each run is replayed using its original capture settings.");
        StringAssert.Contains(html, "The saved report uses different matching or confidence settings.");
        StringAssert.Contains(html, "The saved report’s matching and confidence settings could not be verified.");

        await SessionReport.GenerateAsync(first.Directory);
        await SessionReport.GenerateAsync(second.Directory);
        await RunComparisonReport.GenerateAsync(output, [first.Directory, second.Directory]);
        html = await File.ReadAllTextAsync(output);
        StringAssert.Contains(html, "Open run 1 session report");
        StringAssert.Contains(html, "Open run 2 session report");
        Assert.DoesNotContain("saved report uses different", html, StringComparison.Ordinal);
        Assert.DoesNotContain("settings could not be verified", html, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ReportCanDescribeWhatChangedWithoutEditingTheCapture()
    {
        using var capture = new Capture();
        capture.Tune(1);
        capture.Finish(20);
        var original = await File.ReadAllTextAsync(capture.JournalPath);

        await SessionReport.GenerateAsync(capture.Directory, new ReportOptions { ComparisonNotes = "Filter A & gain B" });
        var reportPath = Path.Combine(capture.Directory, SessionReport.FileName);
        var report = await File.ReadAllTextAsync(reportPath);
        StringAssert.Contains(report, "<h2>What changed</h2><p>Filter A &amp; gain B</p>");
        Assert.AreEqual(original, await File.ReadAllTextAsync(capture.JournalPath));

        await SessionReport.GenerateAsync(capture.Directory);
        report = await File.ReadAllTextAsync(reportPath);
        Assert.IsFalse(report.Contains("<h2>What changed</h2>", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(0.0009, 30.5004, "30 s")]
    [DataRow(0.0009765625, 30.5009765625, "31 s")]
    [DataRow(0.0001, 0.9001, "&lt;1 s")]
    [DataRow(0.25, 60.0, "1m 0s")]
    [DataRow(0.0, 3601.5, "1h 0m 2s")]
    public async Task ComparableTimeRoundsOnlyAfterSummingExactCoverage(double tunedAt, double endedAt, string duration)
    {
        using var capture = new Capture(new CompareSettings { ReceiverTimeoutSeconds = 3600 });
        capture.Tune(tunedAt);
        if (endedAt > 3600)
            capture.Tune(1800);
        capture.Finish(endedAt);

        var analysis = await capture.ReadAsync();
        var expected = (Start.AddSeconds(endedAt) - Start.AddSeconds(tunedAt)).Ticks;
        var series = BuildCharts(analysis.Session, []).Series.Single();
        Assert.AreEqual(expected, series.Time.Sum(bin => bin.ComparableTicks));

        await SessionReport.GenerateAsync(capture.Directory);
        var report = await File.ReadAllTextAsync(Path.Combine(capture.Directory, SessionReport.FileName));
        StringAssert.Contains(report, $"<dt>Comparable time</dt><dd>{duration}</dd>");
        StringAssert.Contains(report, $"<th scope=\"row\">20 m / FT8</th><td>{duration}</td>");
    }

    [TestMethod]
    public async Task StationCountsIncludeAllDecodesAndKeepBoundedSamplesForEachOutcome()
    {
        using var capture = new Capture();
        capture.Tune(1);
        for (var i = 1; i <= 15; i++)
        {
            var slot = i * 15;
            capture.Write(slot + 10, "A", Decode("A", slot, -18));
            capture.Write(slot + 11, "B", Decode("B", slot, -14));
            capture.Write(slot + 12, "A", Decode("A", slot, -23, hz: 1350));
            capture.Write(slot + 13, "B", Decode("B", slot, -20, hz: 1500));
        }
        capture.Finish(245);

        var analysis = await capture.ReadAsync();
        var rows = analysis.Receptions.Select(r => new ReportRow(r, r.A?.ToQso(), r.B?.ToQso())).ToArray();
        var station = BuildCharts(analysis.Session, rows).Series.Single().Stations.Single();

        Assert.AreEqual("K1ABC", station.Callsign);
        Assert.AreEqual(15, station.Both);
        Assert.AreEqual(15, station.OnlyA);
        Assert.AreEqual(15, station.OnlyB);
        Assert.AreEqual(15, station.SnrPairs);
        Assert.AreEqual(4d, station.Median);
        Assert.AreEqual(12, station.Decodes.Count(d => d.Measured));
        Assert.AreEqual(12, station.Decodes.Count(d => d.SnrA is null));
        Assert.AreEqual(12, station.Decodes.Count(d => d.SnrB is null));
        Assert.AreEqual(Start.AddSeconds(15).ToUnixTimeMilliseconds(), station.Decodes[0].Slot);
        Assert.AreEqual(Start.AddSeconds(180).ToUnixTimeMilliseconds(), station.Decodes[^1].Slot);
        Assert.HasCount(15, station.Time);
        var late = station.Time.Single(bin => bin.Index == 14);
        Assert.AreEqual(1, late.Both);
        Assert.AreEqual(1, late.OnlyA);
        Assert.AreEqual(1, late.OnlyB);
        CollectionAssert.AreEqual(new long[] { 4, 1 }, late.DeltaCounts);
        Assert.HasCount(9, station.LaterExamples);
        Assert.AreEqual(3, station.LaterExamples.Count(d => d.Slot == Start.AddSeconds(210).ToUnixTimeMilliseconds()));
    }

    [TestMethod]
    public async Task SignedHistogramPreservesOutcomeCountsWhenExtremeDifferencesShareTailBins()
    {
        using var capture = new Capture();
        capture.Tune(1);
        capture.Write(30, "A", Decode("A", 15, -10));
        capture.Write(31, "B", Decode("B", 15, -36));
        capture.Write(45, "A", Decode("A", 30, -19));
        capture.Write(46, "B", Decode("B", 30, -19));
        capture.Write(60, "A", Decode("A", 45, -40));
        capture.Write(61, "B", Decode("B", 45, -12));
        capture.Finish(65);

        var analysis = await capture.ReadAsync();
        var rows = analysis.Receptions.Select(row => new ReportRow(row, row.A?.ToQso(), row.B?.ToQso())).ToArray();
        var series = BuildCharts(analysis.Session, rows).Series.Single();
        Assert.AreEqual(new PairOutcomes(1, 1, 1), series.Outcomes);
        Assert.AreEqual(0d, series.MedianDelta);
        Assert.HasCount(27, series.Deltas);
        CollectionAssert.AreEqual(
            new[] { new DeltaBin(null, -13, 1), new DeltaBin(0, 0, 1), new DeltaBin(13, null, 1) },
            series.Deltas.Where(bin => bin.Count > 0).ToArray());
        CollectionAssert.AreEqual(new long[] { -26, 1 }, series.Time[1].DeltaCounts);
        CollectionAssert.AreEqual(new long[] { 0, 1 }, series.Time[2].DeltaCounts);
        CollectionAssert.AreEqual(new long[] { 28, 1 }, series.Time[3].DeltaCounts);
    }

    [TestMethod]
    [DataRow("fn20", "FN20", null, null, "FN20", true)]
    [DataRow("FN20", "FN31", null, null, "", false)]
    [DataRow("FN20", "", null, null, "", false)]
    [DataRow("FN20", "FN20", "FN31", null, "", false)]
    [DataRow("FN20", "FN20", "invalid", null, "", false)]
    [DataRow("FN20", "FN20", null, "", "", false)]
    [DataRow("FN20", "FN20", null, "FN31", "FN31", false)]
    public async Task GeographicChartsUseAnAgreedStatusGridUnlessReportOverridesIt(string gridA, string gridB,
        string? laterGrid, string? gridOverride, string expectedGrid, bool inferred)
    {
        using var capture = new Capture();
        var a = TuningStatus("A");
        var b = TuningStatus("B");
        a.DEGrid = gridA;
        b.DEGrid = gridB;
        capture.Write(1, "A", status: a);
        capture.Write(1, "B", status: b);
        capture.Write(30, "A", Decode("A", 15, -16));
        capture.Write(31, "B", Decode("B", 15, -16));
        if (laterGrid is not null)
        {
            a.DEGrid = laterGrid;
            capture.Write(32, "A", status: a);
        }
        capture.Finish(45);

        var options = new ReportOptions { StationGrid = gridOverride };
        var result = await capture.ReadAsync(options);
        Assert.AreEqual(expectedGrid, result.Session.StationGrid);
        Assert.AreEqual(inferred ? expectedGrid : null, result.Session.SharedReportedGrid);
        var reception = result.Receptions.Single();
        var data = BuildCharts(result.Session, [new ReportRow(reception, reception.A?.ToQso(), reception.B?.ToQso())]);
        Assert.AreEqual(expectedGrid.Length > 0, data.HasStationGrid);
        Assert.AreEqual(expectedGrid.Length > 0 ? 1 : 0, data.Series.Single().Located);
    }

    private static Status TuningStatus(string id, string mode = "FT8", bool transmitting = false,
        ulong dialHz = 14_074_000) => new() { Id = id, Mode = mode, Transmitting = transmitting, DialFrequencyInHz = dialHz };

    private static Decode Decode(string id, double time, int snr, string text = "CQ K1ABC FN42",
        uint hz = 1234, string marker = "~", bool isNew = true, bool offAir = false) => new()
        {
            Id = id,
            New = isNew,
            OffAir = offAir,
            Time = Ms(time),
            Mode = marker,
            Snr = snr,
            Message = text,
            OffsetFrequencyHz = hz
        };

    private static WSPRDecode Beacon(string id, int time, ulong hz) => new()
    {
        Id = id,
        New = true,
        Time = Ms(time),
        FrequencyHz = hz,
        Snr = -20,
        Callsign = "K1ABC",
        Grid = "FN42",
        Power = 37
    };

    private static uint Ms(double elapsed) => (uint)Start.AddSeconds(elapsed).TimeOfDay.TotalMilliseconds;

    private static (string[] Headers, List<Dictionary<string, string>> Rows) ReadAnalysisCsv(string directory)
    {
        using var csv = CsvReader.FromFile(Path.Combine(directory, SessionReport.CsvFileName));
        var headers = csv.Headers.ToArray();
        Assert.IsNotEmpty(headers);
        List<Dictionary<string, string>> rows = [];
        while (csv.Read())
        {
            Assert.AreEqual(headers.Length, csv.FieldCount);
            rows.Add(headers.ToDictionary(name => name, name => csv.GetString(name)));
        }
        return (headers, rows);
    }

    private static ReportChartData BuildCharts(SessionAnalysis analysis, ReportRow[] rows)
    {
        var report = new ReportAggregates(analysis, CancellationToken.None);
        foreach (var row in rows)
            report.Add(row);
        return report.Charts.Finish(CancellationToken.None);
    }

    private sealed record AnalyzedCapture(SessionAnalysis Session, List<Reception> Receptions);

    private sealed class Capture : IDisposable
    {
        private StreamWriter? _journal;

        public Capture(CompareSettings? settings = null)
        {
            Directory = System.IO.Directory.CreateTempSubdirectory("wsjtx-compare-test-").FullName;
            _journal = new StreamWriter(JournalPath);
            _journal.WriteLine(JsonSerializer.Serialize(
                new SessionHeader(1, Start, settings ?? new CompareSettings()), SessionJournal.Json));
        }

        public string Directory { get; }
        public string JournalPath => Path.Combine(Directory, SessionJournal.FileName);

        public void Tune(double at, string mode = "FT8")
        {
            Write(at, "A", status: TuningStatus("A", mode));
            Write(at, "B", status: TuningStatus("B", mode));
        }

        public void Write(double at, string id, Decode? decode = null, Status? status = null,
            WSPRDecode? wspr = null, bool closed = false, bool conflict = false, string? endpoint = null) =>
            WriteEntry(new SessionEvent(Start.AddSeconds(at), id, endpoint ?? id + "-endpoint", Status: status,
                Decode: decode, Wspr: wspr, Closed: closed, ConflictingEndpoint: conflict));

        private void WriteEntry(SessionEvent entry) =>
            _journal!.WriteLine(JsonSerializer.Serialize(entry, SessionJournal.Json));

        public void Finish(double at)
        {
            WriteEntry(new SessionEvent(Start.AddSeconds(at), Ended: true));
            CloseWriter();
        }

        public void CloseWriter()
        {
            _journal?.Dispose();
            _journal = null;
        }

        public async Task<AnalyzedCapture> ReadAsync(ReportOptions? options = null)
        {
            await using var stream = File.OpenRead(JournalPath);
            List<Observation> observations = [];
            var session = await SessionAnalysis.ReadJournalAsync(stream, options, observations.Add, CancellationToken.None);
            return new AnalyzedCapture(session, session.Match(observations.OrderBy(o => o.Slot), CancellationToken.None).ToList());
        }

        public void Dispose()
        {
            CloseWriter();
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
