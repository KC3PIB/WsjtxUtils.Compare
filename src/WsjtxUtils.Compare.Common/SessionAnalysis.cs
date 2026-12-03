using System.Text.Json;
using WsjtxUtils.WsjtxMessages.Messages;
using WsjtxUtils.WsjtxMessages.QsoParsing;

namespace WsjtxUtils.Compare.Common;

internal sealed record Observation(bool IsA, DateTimeOffset ReceivedAt, DateTimeOffset DecodeAt,
    DateTimeOffset Slot, Tuning Tuning, string Message, ulong FrequencyHz, Decode Source, WSPRDecode? Wspr)
{
    public WsjtxQso ToQso()
    {
        var qso = Wspr is { } wspr
            ? new WsjtxQso(Source, "", "", wspr.Callsign, wspr.Grid,
                wspr.Power.ToString(System.Globalization.CultureInfo.InvariantCulture))
            : WsjtxQsoParser.ParseDecode(Source);
        qso.Time = DecodeAt.UtcDateTime;
        return qso;
    }
}

internal readonly record struct Reception(Observation? A, Observation? B)
{
    public Observation First => A ?? B!;
    public bool Paired => A is not null && B is not null;
    public bool FlaggedPair => Paired && (A!.Source.LowConfidence || B!.Source.LowConfidence);
    public double SnrDifference => (double)B!.Source.Snr - A!.Source.Snr;

    public bool UsesPairedSnr(bool includeLowConfidence) => Paired && (includeLowConfidence || !FlaggedPair);
}

internal sealed record ListeningInterval(DateTimeOffset From, DateTimeOffset Until, Tuning Tuning);

internal sealed record ReceiverInterval(DateTimeOffset From, DateTimeOffset Until, ReceiverState A, ReceiverState B)
{
    public Tuning? ComparableTuning => A.Listening is { } tuning && B.Listening == tuning ? tuning : null;
}

internal sealed class SessionAnalysis
{
    public SessionHeader Header { get; }
    public string StationGrid => SharedReportedGrid ?? Header.Settings.StationGrid;
    public string? SharedReportedGrid { get; private set; }
    public DateTimeOffset EndedAt { get; private set; }
    public bool Complete { get; private set; }
    public CaptureTransportStats? Transport { get; private set; }
    public ReceiverTimeline A { get; }
    public ReceiverTimeline B { get; }
    public SortedDictionary<string, int> Exclusions { get; } = new(StringComparer.Ordinal);
    public List<ListeningInterval> Listening { get; } = [];
    public List<ReceiverInterval> ReceiverIntervals { get; } = [];

    private SessionAnalysis(SessionHeader header)
    {
        Header = header;
        EndedAt = header.StartedAt;
        var timeout = TimeSpan.FromSeconds(header.Settings.ReceiverTimeoutSeconds);
        A = new ReceiverTimeline(header.StartedAt, timeout);
        B = new ReceiverTimeline(header.StartedAt, timeout);
    }

    public static async Task<SessionAnalysis> ReadJournalAsync(Stream stream, ReportOptions? options,
        Action<Observation> observe, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, leaveOpen: true);
        var header = await SessionJournal.ReadHeaderAsync(reader, cancellationToken).ConfigureAwait(false);
        options?.ApplyTo(header.Settings);
        header.Settings.Validate();
        var analysis = new SessionAnalysis(header);
        var inferGrid = options?.StationGrid is null && header.Settings.StationGrid.Length == 0;
        string? candidateGrid = null;
        var sawGridA = false;
        var sawGridB = false;
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            SessionEvent entry;
            try
            {
                entry = JsonSerializer.Deserialize<SessionEvent>(line, SessionJournal.Json)
                    ?? throw new InvalidDataException("Missing session event.");
            }
            catch (JsonException) when (!analysis.Complete)
            {
                if (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is not null)
                    throw;
                // A forced exit can leave a partial trailing record.
                analysis.Exclude("Unreadable trailing journal record");
                break;
            }

            if (entry.At < analysis.EndedAt || analysis.Complete)
                throw new InvalidDataException("Session events are out of order or follow the end marker.");
            analysis.EndedAt = entry.At;
            if (entry.Ended)
            {
                analysis.Complete = true;
                analysis.Transport = entry.Transport;
                continue;
            }
            var isA = entry.Id == header.Settings.ReceiverA.Id;
            if (!isA && entry.Id != header.Settings.ReceiverB.Id)
                throw new InvalidDataException("Session contains an unconfigured receiver ID.");
            if (entry.ConflictingEndpoint)
            {
                analysis.Exclude("Conflicting receiver endpoint");
                continue;
            }

            if (inferGrid && entry.Status?.DEGrid?.Trim() is { Length: > 0 } reportedGrid)
            {
                if (candidateGrid is null && Maidenhead.TryGetCenter(reportedGrid, out _))
                    candidateGrid = reportedGrid.ToUpperInvariant();
                inferGrid = string.Equals(reportedGrid, candidateGrid, StringComparison.OrdinalIgnoreCase);
                sawGridA |= isA;
                sawGridB |= !isA;
            }

            var timeline = isA ? analysis.A : analysis.B;
            timeline.Observe(entry);
            if ((entry.Decode is not null || entry.Wspr is not null) &&
                analysis.MakeObservation(entry, isA, timeline) is { } observation)
                observe(observation);
        }
        if (inferGrid && sawGridA && sawGridB)
            analysis.SharedReportedGrid = candidateGrid;
        analysis.A.AdvanceTo(analysis.EndedAt);
        analysis.B.AdvanceTo(analysis.EndedAt);
        analysis.BuildListeningIntervals(cancellationToken);
        return analysis;
    }

    private Observation? MakeObservation(SessionEvent entry, bool isA, ReceiverTimeline timeline)
    {
        var decode = entry.Decode;
        var wspr = entry.Wspr;
        var isNew = decode?.New ?? wspr!.New;
        var offAir = decode?.OffAir ?? wspr!.OffAir;
        var milliseconds = decode?.Time ?? wspr!.Time;
        if (!isNew || offAir)
        {
            Exclude(!isNew ? "Historical replay" : "Off-air WAV decode");
            return null;
        }
        if (milliseconds >= 86_400_000)
        {
            Exclude("Invalid UTC decode time");
            return null;
        }
        var decodeAt = Radio.DecodeTime(entry.At, milliseconds);
        // A queued decode can follow a tuning or TX change. Use the receiver's state at the transmission.
        var decodedMode = wspr is null ? decode!.DecodeModeNotationsToString() : "WSPR";
        var initialPeriod = Radio.Period(decodedMode, 0);
        var approximateSlot = initialPeriod > 0 ? Radio.Slot(decodeAt, initialPeriod) : decodeAt;
        var tuning = timeline.At(approximateSlot).Tuning;
        if (tuning is null)
        {
            Exclude("Missing status at start of transmission");
            return null;
        }
        if (tuning.Mode != decodedMode || tuning.Period <= 0 || tuning.DialHz == 0)
        {
            Exclude("Unsupported or inconsistent dial frequency, mode or period");
            return null;
        }

        var slot = Radio.Slot(decodeAt, tuning.Period);
        if (timeline.At(slot).Connection != timeline.Connection)
        {
            Exclude("Decode belongs to an earlier receiver connection");
            return null;
        }
        // A decode rounded down by WSJT-X can still refer to the next nominal slot.
        var error = Math.Abs((decodeAt - slot).TotalSeconds);
        if (error > Header.Settings.IsCorrelatedDecodeWiggleTimeInSeconds || error >= tuning.Period / 2)
        {
            Exclude("Decode time outside slot tolerance");
            return null;
        }
        var message = wspr is null ? Radio.NormalizeDecode(decode!) :
            Radio.Normalize(FormattableString.Invariant($"{wspr.Callsign} {wspr.Grid} {wspr.Power}"));
        if (message.Length == 0 || (wspr is not null && string.IsNullOrWhiteSpace(wspr.Callsign)))
        {
            Exclude("Empty decode");
            return null;
        }

        var hz = wspr?.FrequencyHz ?? (tuning.DialHz + decode!.OffsetFrequencyHz);
        decode ??= new Decode
        {
            Id = entry.Id,
            Time = milliseconds,
            Mode = "WSPR",
            Message = message,
            OffsetFrequencyHz = hz >= tuning.DialHz ? (uint)Math.Min(hz - tuning.DialHz, uint.MaxValue) : 0,
            OffsetTimeSeconds = wspr!.DeltaTimeSeconds,
            Snr = wspr.Snr,
            New = true
        };
        return new Observation(isA, entry.At, decodeAt, slot, tuning, message, hz, decode, wspr);
    }

    private void BuildListeningIntervals(CancellationToken cancellationToken)
    {
        var cutPoints = A.Changes.Select(c => c.At).Concat(B.Changes.Select(c => c.At))
            .Append(EndedAt).Distinct().Order().ToArray();
        for (var i = 1; i < cutPoints.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var at = cutPoints[i - 1];
            var interval = new ReceiverInterval(at, cutPoints[i], A.At(at), B.At(at));
            ReceiverIntervals.Add(interval);
            if (interval.ComparableTuning is { } tuning)
                Listening.Add(new ListeningInterval(at, interval.Until, tuning));
        }
    }

    // Both storage paths order by slot and preserve arrival order within each slot.
    public IEnumerable<Reception> Match(IEnumerable<Observation> ordered, CancellationToken cancellationToken)
    {
        using var source = ordered.GetEnumerator();
        var hasNext = source.MoveNext();
        List<Observation> slot = [];
        List<Reception> matched = [];
        while (hasNext)
        {
            var at = source.Current.Slot;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = source.Current;
                var until = item.Slot.AddSeconds(item.Tuning.Period);
                if (until > EndedAt || !A.WasListening(item.Tuning, item.Slot, until) ||
                    !B.WasListening(item.Tuning, item.Slot, until))
                    Exclude("Receivers not comparable for the full transmission");
                else
                    slot.Add(item);
                hasNext = source.MoveNext();
            } while (hasNext && source.Current.Slot == at);

            foreach (var group in slot.GroupBy(o => (o.Tuning, o.Message)))
                MatchObservations(group, matched, cancellationToken);

            foreach (var reception in matched)
                yield return reception;
            matched.Clear();
            slot.Clear();
        }
    }

    private void MatchObservations(IGrouping<(Tuning, string), Observation> group, List<Reception> matched,
        CancellationToken cancellationToken)
    {
        var count = group.Count();
        if (count == 1)
        {
            var observation = group.First();
            AddExclusive(observation, matched);
            return;
        }

        if (count == 2)
        {
            var first = group.First();
            var second = group.Last();
            if (first.IsA != second.IsA)
            {
                var (a, b) = first.IsA ? (first, second) : (second, first);
                if (CanPair(a, b))
                    matched.Add(new Reception(a, b));
                else
                {
                    AddExclusive(a, matched);
                    AddExclusive(b, matched);
                }
                return;
            }
        }

        var unique = group.DistinctBy(o => (o.IsA, o.DecodeAt, o.FrequencyHz, o.Source.Snr,
            o.Source.OffsetTimeSeconds, o.Source.LowConfidence, o.Wspr?.FrequencyDriftHz)).ToArray();
        Exclude("Duplicate observation", count - unique.Length);
        MatchGroup(unique, matched, cancellationToken);
    }

    private void AddExclusive(Observation observation, List<Reception> receptions)
    {
        if (observation.Source.LowConfidence && !Header.Settings.IncludeLowConfidence)
            Exclude("Unpaired low-confidence decode");
        else
            receptions.Add(observation.IsA ? new Reception(observation, null) : new Reception(null, observation));
    }

    private bool CanPair(Observation a, Observation b)
    {
        var frequencyDifference = Math.Max(a.FrequencyHz, b.FrequencyHz) - Math.Min(a.FrequencyHz, b.FrequencyHz);
        return frequencyDifference <= (ulong)Header.Settings.SignalFrequencyToleranceHz &&
            Math.Abs((a.ReceivedAt - b.ReceivedAt).TotalSeconds) <= Header.Settings.AmountOfSecondsInBufferWithNoMatchIsUncorrelated;
    }

    private void MatchGroup(Observation[] items, List<Reception> receptions, CancellationToken cancellationToken)
    {
        var a = items.Where(o => o.IsA).ToArray();
        var b = items.Where(o => !o.IsA).ToArray();
        var aCandidates = new (int Count, int Partner)[a.Length];
        var bDegree = new int[b.Length];
        bool[]? confirmedA = null;
        bool[]? confirmedB = null;

        // Keep a low-confidence candidate from making a normal-confidence match ambiguous.
        if (!Header.Settings.IncludeLowConfidence && items.Any(o => o.Source.LowConfidence))
        {
            confirmedA = new bool[a.Length];
            confirmedB = new bool[b.Length];
            for (var i = 0; i < a.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (a[i].Source.LowConfidence)
                    continue;
                for (var j = 0; j < b.Length; j++)
                {
                    if (b[j].Source.LowConfidence || !CanPair(a[i], b[j]))
                        continue;
                    confirmedA[i] = true;
                    confirmedB[j] = true;
                }
            }
        }
        for (var i = 0; i < a.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var j = 0; j < b.Length; j++)
            {
                if (!CanPair(a[i], b[j]))
                    continue;
                if (confirmedA is not null &&
                    ((confirmedA[i] && b[j].Source.LowConfidence) || (confirmedB![j] && a[i].Source.LowConfidence)))
                    continue;
                aCandidates[i] = (aCandidates[i].Count + 1, j);
                bDegree[j]++;
            }
        }

        var matched = 0;
        for (var i = 0; i < a.Length; i++)
        {
            var (count, partner) = aCandidates[i];
            if (count == 1 && bDegree[partner] == 1)
            {
                receptions.Add(new Reception(a[i], b[partner]));
                matched++;
            }
        }
        var exclusive = 0;
        for (var i = 0; i < a.Length; i++)
        {
            if (aCandidates[i].Count != 0)
                continue;
            AddExclusive(a[i], receptions);
            exclusive++;
        }
        for (var j = 0; j < b.Length; j++)
        {
            if (bDegree[j] != 0)
                continue;
            AddExclusive(b[j], receptions);
            exclusive++;
        }
        Exclude("Ambiguous pairing", items.Length - 2 * matched - exclusive);
    }

    private void Exclude(string reason, int count = 1)
    {
        if (count > 0)
            Exclusions[reason] = Exclusions.GetValueOrDefault(reason) + count;
    }
}
