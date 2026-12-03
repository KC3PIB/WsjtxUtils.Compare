using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using WsjtxUtils.Compare.Common;
using static WsjtxUtils.Compare.ConsoleApp.TerminalDashboard;

namespace WsjtxUtils.Compare.ConsoleApp;

internal sealed class LiveSessionView : View
{
    private readonly Label _state = Line(0, 0, "Start a capture from Setup.");
    private readonly Label _health = Line(0, 1);
    private readonly Label _transport = Line(0, 2);
    private readonly Label _path = Line(0, 4);
    private readonly Label _captureHealth = Line(0, 3);
    private readonly ReceiverCard _receiverA = new("Receiver A", DashboardTheme.ReceiverA);
    private readonly ReceiverCard _receiverB = new("Receiver B", DashboardTheme.ReceiverB);
    private readonly FrameView _chart = DashboardTheme.Frame("Live decode activity", DashboardTheme.Card);
    private readonly Label _chartHeading = Line(0, 0, "Live decode activity");
    private readonly Label _chartScale = Line(0, 1);
    private readonly Label[] _chartA = ChartRows(DashboardTheme.ReceiverA);
    private readonly Label[] _chartB = ChartRows(DashboardTheme.ReceiverB);
    private readonly Label _chartTime = Line(3, 4);
    private readonly Button _stop;
    private CaptureSnapshot? _lastSnapshot;
    private bool _framed;
    private bool _showChartTime;
    private int _chartRows;

    public LiveSessionView(Action stop)
    {
        Y = 2;
        Width = Dim.Fill();
        Height = Dim.Fill(1);
        CanFocus = true;
        _stop = MakeButton("_Stop & report", 0, Pos.AnchorEnd(1), stop);
        DashboardTheme.Apply(_stop, DashboardTheme.Primary);
        DashboardTheme.Apply(_path, DashboardTheme.Muted);
        DashboardTheme.Apply(_captureHealth, DashboardTheme.Muted);
        _chart.CanFocus = false;
        _chart.Add(_chartHeading, _chartScale, _chartTime);
        _chart.Add(_chartA);
        _chart.Add(_chartB);
        Add(_state, _health, _transport, _captureHealth, _path, _receiverA.Frame, _receiverB.Frame, _chart, _stop);
        ViewportChanged += (_, _) => Arrange(Viewport.Width, Viewport.Height);
        Arrange(78, 19);
        ClearReceiverActivity();
    }

    public bool StopEnabled { set => _stop.Enabled = value; }

    public void ShowState(string state) => SetState(state, DashboardTheme.Muted);

    public void Starting()
    {
        SetState("Starting capture…", DashboardTheme.Muted);
        _path.Text = "";
        _stop.Text = "_Stop & report";
        ClearReceiverActivity();
    }

    public void Rebuilding(string directory)
    {
        SetState("Rebuilding saved report…", DashboardTheme.Muted);
        _path.Text = DisplayText(directory);
        _stop.Text = "_Cancel report";
        ClearReceiverActivity();
    }

    public void RenderCapture(CaptureSnapshot snapshot, DateTimeOffset now, bool active, bool stopping)
    {
        now = snapshot.Ended ?? now;
        if (snapshot.Started is { } started)
        {
            var elapsed = now > started ? now - started : TimeSpan.Zero;
            var duration = Elapsed(elapsed);
            if (!active)
                SetState($"Capture ended · {duration}", DashboardTheme.Muted);
            else if (snapshot.Reporting)
                SetState("Writing the report and analysis CSV…", DashboardTheme.Muted);
            else if (stopping)
                SetState("Draining queued UDP packets…", DashboardTheme.Warning);
            else
                SetState(snapshot.ScheduledStop is { } stop
                    ? $"Capturing · {duration} · Auto-stop {Elapsed(stop - now)}"
                    : $"Capturing · {duration} · UDP {snapshot.Endpoint}", DashboardTheme.Good);
        }
        else if (!active)
            SetState("Capture did not start. Check the status message.", DashboardTheme.Error);

        var transport = snapshot.Transport;
        if (transport.JournalFailures > 0)
            SetState("Capture stopped · Journal write failed", DashboardTheme.Error);
        _transport.Text = snapshot.Started is null ? "" :
            $"UDP {transport.Received:N0} · Accepted {transport.Accepted:N0} · Rejected {transport.Rejected:N0} · Conflicts {transport.EndpointConflicts:N0}";
        DashboardTheme.Apply(_transport, transport.Rejected > 0 ? DashboardTheme.Warning : DashboardTheme.Muted);
        _captureHealth.Text = snapshot.Started is null ? "" :
            $"Comparable {Elapsed(snapshot.ComparableTime)} · Gaps {snapshot.Gaps} · Journal " +
            (snapshot.LastJournalWrite is { } written ? $"{written:HH:mm:ss} UTC" : "waiting");
        _path.Text = snapshot.Directory is { } directory ? $"Session · {DisplayText(Path.GetFileName(directory))}" : "";
        _receiverA.Update(snapshot.A, now);
        _receiverB.Update(snapshot.B, now);
        var (message, tone) = active && !stopping && !snapshot.Reporting
            ? MeasurementState(snapshot, now) : ("", DashboardTheme.Muted);
        _health.Text = message;
        DashboardTheme.Apply(_health, tone);
        _receiverA.Frame.Visible = _receiverB.Frame.Visible = _chart.Visible = true;
        _lastSnapshot = snapshot;
        RenderChart(snapshot);
        _stop.Text = active && snapshot.Reporting ? "_Cancel report"
            : active && stopping ? "Stopping…" : "_Stop & report";
    }

    private void Arrange(int width, int height)
    {
        if (width < 1 || height < 1)
            return;
        _framed = width >= 94 && height >= 17;
        var shallow = height < 16;
        _path.Visible = !shallow;
        _receiverA.Arrange(_framed, shallow);
        _receiverB.Arrange(_framed, shallow);
        _transport.Visible = height >= 9;
        _captureHealth.Visible = height >= 13;
        var receiverTop = shallow ? (_captureHealth.Visible ? 4 : _transport.Visible ? 3 : 2) : 5;
        _receiverA.Frame.Y = receiverTop;
        _receiverB.Frame.Y = _framed ? Pos.Top(_receiverA.Frame) : Pos.Bottom(_receiverA.Frame);
        _receiverB.Frame.X = _framed ? Pos.Right(_receiverA.Frame) + 1 : 0;
        _receiverA.Frame.Width = _framed ? (width - 1) / 2 : Dim.Fill();
        _receiverB.Frame.Width = Dim.Fill();
        _chart.Y = Pos.Bottom(_receiverB.Frame);
        _chart.Width = Dim.Fill();
        DashboardTheme.ArrangeCard(_chart, _chartHeading, _framed);
        _chartHeading.Visible = !_framed && !shallow;
        var row = _framed || shallow ? 0 : 1;
        _chartScale.Y = row;
        var cardsAndBorder = shallow ? 6 : 8;
        var availableRows = height - receiverTop - cardsAndBorder - 1;
        _chartRows = Math.Clamp((availableRows - row - 2) / 2, 1, _chartA.Length);
        for (var i = 0; i < _chartA.Length; i++)
        {
            _chartA[i].Visible = _chartB[i].Visible = i < _chartRows;
            _chartA[i].Y = row + 1 + i;
            _chartB[i].Y = row + 1 + _chartRows + i;
        }
        _chartTime.Y = row + 1 + _chartRows * 2;
        _showChartTime = availableRows > row + 1 + _chartRows * 2;
        _chartTime.Visible = _showChartTime;
        _chart.Height = Dim.Fill(1);
        if (_lastSnapshot is { } snapshot)
            RenderChart(snapshot);
    }

    private static string Elapsed(TimeSpan value)
    {
        var span = value < TimeSpan.Zero ? TimeSpan.Zero : value;
        return $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
    }

    private void SetState(string text, Scheme scheme)
    {
        _state.Text = text;
        DashboardTheme.Apply(_state, scheme);
    }

    private void ClearReceiverActivity()
    {
        _lastSnapshot = null;
        _health.Text = "";
        _captureHealth.Text = "";
        _transport.Text = "";
        _receiverA.Frame.Visible = _receiverB.Frame.Visible = _chart.Visible = false;
    }

    private void RenderChart(CaptureSnapshot snapshot)
    {
        var max = Math.Max(snapshot.A.RecentDecodes.Max(), snapshot.B.RecentDecodes.Max());
        var width = Math.Clamp(Viewport.Width - (_framed ? 5 : 3), 0, CaptureMonitor.BucketCount * 2);
        var pace = width < CaptureMonitor.BucketCount ? "peak per column" : $"{CaptureMonitor.BucketSeconds} s bins";
        _chartScale.Text = $"Decodes · {pace} · shared scale 0–{max}";
        SetChartRows(_chartA, snapshot.A.RecentDecodes, "A  ", width, max);
        SetChartRows(_chartB, snapshot.B.RecentDecodes, "B  ", width, max);
        if (_showChartTime)
        {
            var minutes = CaptureMonitor.BucketCount * CaptureMonitor.BucketSeconds / 60;
            _chartTime.Text = $"{minutes} min ago".PadRight(Math.Max(0, width - 3)) + "now";
        }
    }

    private static (string Message, Scheme Tone) MeasurementState(CaptureSnapshot snapshot, DateTimeOffset now)
    {
        var (a, b) = (snapshot.A, snapshot.B);
        if (!a.Connected || !b.Connected)
        {
            var waiting = (!a.Connected, !b.Connected) switch
            {
                (true, true) => "Waiting for both receivers",
                (true, false) => $"Waiting for A · {ReceiverState(a)}",
                _ => $"Waiting for B · {ReceiverState(b)}"
            };
            return (waiting, DashboardTheme.Warning);
        }

        if (a.Transmitting || b.Transmitting)
            return (a.Transmitting && b.Transmitting ? "Paused · Both receivers are transmitting"
                : $"Paused · Receiver {(a.Transmitting ? "A" : "B")} is transmitting", DashboardTheme.Warning);

        var supportedA = a.Tuning is { IsSupported: true };
        var supportedB = b.Tuning is { IsSupported: true };
        if (!supportedA || !supportedB)
        {
            var waitingFor = (!supportedA, !supportedB) switch
            {
                (true, true) => "both receivers",
                (true, false) => "A",
                _ => "B"
            };
            return ($"Waiting for supported status from {waitingFor}", DashboardTheme.Warning);
        }

        if (snapshot.FirstFullSlotStart is not { } first)
            return ($"Paused · {TuningMismatch(a.Tuning!, b.Tuning!)}", DashboardTheme.Warning);
        if (now < first)
            return ($"Waiting for full slot · {first:HH:mm:ss.FFF} UTC", DashboardTheme.Warning);
        return ($"Measuring · Matching tuning · {DescribeTuning(a.Tuning!)}", DashboardTheme.Good);
    }

    private static string ReceiverState(ReceiverActivity receiver) => receiver switch
    {
        { Closed: true } => "Disconnected",
        { LastPacket: null } => "Waiting for traffic",
        { Connected: false } => "Stale traffic",
        { Tuning: null } => "Waiting for fresh status",
        { Quiet: true } => "No recent decodes",
        { Transmitting: true } => "Transmitting",
        { Tuning.IsSupported: true } => "Tuned",
        _ => "Waiting for supported tuning"
    };

    private static Label[] ChartRows(Scheme scheme)
    {
        Label[] rows = [Line(0, 0), Line(0, 0), Line(0, 0)];
        foreach (var row in rows)
            DashboardTheme.Apply(row, scheme);
        return rows;
    }

    private void SetChartRows(Label[] rows, int[] counts, string prefix, int width, int max)
    {
        Span<int> height = stackalloc int[width];
        for (var i = 0; i < width; i++)
        {
            var from = i * counts.Length / width;
            var until = Math.Max(from + 1, (i + 1) * counts.Length / width);
            var peak = 0;
            foreach (var count in counts.AsSpan(from, until - from))
                peak = Math.Max(peak, count);
            height[i] = peak == 0 ? 0 : (int)((peak * 8L * _chartRows + max - 1) / max);
        }

        const string blocks = " ▁▂▃▄▅▆▇█";
        Span<char> text = stackalloc char[width + 3];
        for (var row = 0; row < _chartRows; row++)
        {
            var bottom = row == _chartRows - 1;
            var offset = (_chartRows - 1 - row) * 8;
            if (bottom)
                prefix.AsSpan().CopyTo(text);
            else
                text[..3].Fill(' ');
            for (var i = 0; i < width; i++)
            {
                var level = Math.Clamp(height[i] - offset, 0, 8);
                text[i + 3] = bottom && level == 0 ? '·' : blocks[level];
            }
            rows[row].Text = new string(text);
        }
    }

    private sealed class ReceiverCard
    {
        private readonly string _title;
        private readonly Label _name = Line(0, 0);
        private readonly Label _tuning = Line(0, 1);
        private readonly Label _activity = Line(0, 2);
        private readonly Label _packet = Line(0, 3);
        private bool _framed;
        private bool _shallow;
        private string _currentName = "";

        public ReceiverCard(string title, Scheme scheme)
        {
            _title = title;
            Frame = DashboardTheme.Frame(title, scheme);
            Frame.CanFocus = false;
            Frame.Add(_name, _tuning, _activity, _packet);
        }

        public FrameView Frame { get; }

        public void Arrange(bool framed, bool shallow)
        {
            _framed = framed;
            _shallow = shallow;
            Frame.BorderStyle = framed ? LineStyle.Single : LineStyle.None;
            Frame.Height = framed ? 6 : shallow ? 3 : 4;
            _packet.Visible = !shallow;
            ShowName();
        }

        private void ShowName() => _name.Text = _framed ? _currentName : $"{_title} · {_currentName}";

        public void Update(ReceiverActivity receiver, DateTimeOffset now)
        {
            _currentName = DisplayText(receiver.Name);
            ShowName();
            var state = ReceiverState(receiver);
            _tuning.Text = receiver.Tuning is { } tuning ? $"{state} · {DescribeTuning(tuning)}" : state;
            var recent = 0;
            foreach (var count in receiver.RecentDecodes.AsSpan()[^(60 / CaptureMonitor.BucketSeconds)..])
                recent += count;
            var age = receiver.LastPacket is { } last
                ? $"Last packet {Math.Max(0, (int)(now - last).TotalSeconds)} s ago" : "No packets received";
            _activity.Text = _shallow ? $"{receiver.Decodes:N0} total · {recent:N0}/min · {age}"
                : $"{receiver.Decodes:N0} decodes · {recent:N0} in last minute";
            _packet.Text = receiver.Conflicts > 0 ? $"{age} · {receiver.Conflicts:N0} conflicting packets" : age;
        }
    }
}
