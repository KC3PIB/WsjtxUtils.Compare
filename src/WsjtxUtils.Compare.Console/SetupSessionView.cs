using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using WsjtxUtils.Compare.Common.Settings;
using static WsjtxUtils.Compare.ConsoleApp.TerminalDashboard;

namespace WsjtxUtils.Compare.ConsoleApp;

internal sealed class SetupSessionView : View
{
    private const string DiscoveryInstructions = "Select Detect to find WSJT-X feeds.";
    private readonly FrameView _network = DashboardTheme.Frame("UDP destination", DashboardTheme.Card);
    private readonly FrameView _receiverA = DashboardTheme.Frame("Receiver A", DashboardTheme.ReceiverA);
    private readonly FrameView _receiverB = DashboardTheme.Frame("Receiver B", DashboardTheme.ReceiverB);
    private readonly FrameView _session = DashboardTheme.Frame("Session details", DashboardTheme.Card);
    private readonly FrameView _discovery = DashboardTheme.Frame("Discovered receivers", DashboardTheme.Card);
    private readonly Label _networkTitle = Line(0, 0, "UDP destination");
    private readonly Label _titleA = Line(0, 0, "Receiver A");
    private readonly Label _titleB = Line(0, 0, "Receiver B");
    private readonly Label _sessionTitle = Line(0, 0, "Session details");
    private readonly Label _networkHint = Line(0, 1);
    private readonly Label _readiness = Line(0, 0);
    private readonly Field _address;
    private readonly Field _port;
    private readonly Field _idA;
    private readonly Field _labelA;
    private readonly Field _idB;
    private readonly Field _labelB;
    private readonly Field _sessionName;
    private readonly Field _grid;
    private readonly Field _output;
    private readonly Field _duration;
    private readonly Field[] _fields;
    private readonly Button _assignA;
    private readonly Button _assignB;
    private readonly Button _save;
    private readonly Button _start;

    public SetupSessionView(CompareSettings settings, Action detect, Action assignA, Action assignB, Action save, Action start)
    {
        Y = 2;
        Width = Dim.Fill();
        Height = Dim.Fill(1);
        CanFocus = true;

        _network.Add(_networkTitle, _networkHint);
        _receiverA.Add(_titleA);
        _receiverB.Add(_titleB);
        _session.Add(_sessionTitle);
        _address = new Field(_network, "Listen IP", settings.Server.Address);
        _port = new Field(_network, "UDP port", settings.Server.Port.ToString(CultureInfo.InvariantCulture));
        _idA = new Field(_receiverA, "A ID", settings.ReceiverA.Id);
        _labelA = new Field(_receiverA, "Label", settings.ReceiverA.Label);
        _idB = new Field(_receiverB, "B ID", settings.ReceiverB.Id);
        _labelB = new Field(_receiverB, "Label", settings.ReceiverB.Label);
        _sessionName = new Field(_session, "Name", settings.SessionLabel);
        _grid = new Field(_session, "Grid", settings.StationGrid);
        _output = new Field(_session, "Folder", settings.OutputDirectory);
        _duration = new Field(_session, "Duration", settings.CaptureDuration?.ToString("c", CultureInfo.InvariantCulture) ?? "");
        _fields = [_address, _port, _idA, _labelA, _idB, _labelB, _sessionName, _grid, _output, _duration];
        _receiverA.Add(ReadyA);
        _receiverB.Add(ReadyB);

        Receivers.SetSource(new ObservableCollection<string>());
        _discovery.Add(DiscoveryHint, Receivers);
        Detect = MakeButton("_Detect", 0, Pos.AnchorEnd(3), detect);
        _assignA = MakeButton("Use for _A", Pos.Right(Detect) + 1, Pos.Top(Detect), assignA);
        _assignB = MakeButton("Use for _B", Pos.Right(_assignA) + 1, Pos.Top(Detect), assignB);
        _readiness.Y = Pos.AnchorEnd(2);
        _start = MakeButton("_Start capture", 0, Pos.AnchorEnd(1), start);
        _save = MakeButton("Sa_ve profile", Pos.Right(_start) + 1, Pos.Top(_start), save);
        DashboardTheme.Apply(_start, DashboardTheme.Primary);
        Add(_network, _receiverA, _receiverB, _session, _discovery, Detect, _assignA, _assignB, _readiness, _start, _save);
        ViewportChanged += (_, _) => Arrange(Viewport.Width, Viewport.Height);
        Arrange(78, 19);
    }

    public TextField Address => _address.Input;
    public TextField Port => _port.Input;
    public TextField IdA => _idA.Input;
    public TextField IdB => _idB.Input;
    public TextField LabelA => _labelA.Input;
    public TextField LabelB => _labelB.Input;
    public TextField SessionName => _sessionName.Input;
    public TextField Grid => _grid.Input;
    public TextField Output => _output.Input;
    public TextField Duration => _duration.Input;
    public Label ReadyA { get; } = Line(0, 0);
    public Label ReadyB { get; } = Line(0, 0);
    public Label DiscoveryHint { get; } = Line(0, 0, DiscoveryInstructions);
    public ListView Receivers { get; } = new() { Y = 1, Width = Dim.Fill(), Height = Dim.Fill() };
    public Button Detect { get; }

    public void ShowReadiness(string message, bool ready, IPAddress? address)
    {
        _readiness.Text = message;
        _start.Text = ready ? "_Start capture" : "_Start anyway";
        _networkHint.Text = address is null ? "Enter a numeric IP address and UDP port."
            : IPAddress.IsLoopback(address) ? "Remote WSJT-X needs a LAN listen IP or a wildcard bind."
            : address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)
                ? "On WSJT-X, enter this computer's LAN IP and the UDP port."
                : "Enter this listen IP and UDP port in both WSJT-X instances.";
        DashboardTheme.Apply(_readiness, ready ? DashboardTheme.Good : DashboardTheme.Warning);
    }

    public void SetEditable(bool editable, bool canAssign, bool validSettings)
    {
        foreach (var field in _fields)
            field.Input.Enabled = editable;
        Detect.Enabled = editable;
        _assignA.Enabled = _assignB.Enabled = editable && canAssign;
        _start.Enabled = _save.Enabled = editable && validSettings;
    }

    private void Arrange(int width, int height)
    {
        if (width < 1 || height < 1)
            return;
        var wide = width >= 94 && height >= 19;
        var shallow = height < 16;
        DashboardTheme.ArrangeCard(_network, _networkTitle, wide);
        DashboardTheme.ArrangeCard(_receiverA, _titleA, wide);
        DashboardTheme.ArrangeCard(_receiverB, _titleB, wide);
        DashboardTheme.ArrangeCard(_session, _sessionTitle, wide);
        _discovery.BorderStyle = wide ? LineStyle.Single : LineStyle.None;
        _networkTitle.Visible = _titleA.Visible = _titleB.Visible = _sessionTitle.Visible = !wide && !shallow;
        _networkHint.Visible = wide;

        var sectionRow = shallow || wide ? 0 : 1;
        _network.Width = _session.Width = _discovery.Width = Dim.Fill();
        _network.Height = wide ? 4 : sectionRow + 1;
        var innerWidth = Math.Max(1, width - (wide ? 2 : 0));
        var addressWidth = Math.Max(1, innerWidth - 16);
        _address.Place(0, sectionRow, addressWidth, 10);
        _port.Place(addressWidth + 1, sectionRow, 15, 9);

        _receiverA.Y = Pos.Bottom(_network);
        _receiverB.Y = wide ? Pos.Top(_receiverA) : Pos.Bottom(_receiverA);
        _receiverB.X = wide ? Pos.Right(_receiverA) + 1 : 0;
        _receiverA.Width = wide ? (width - 1) / 2 : Dim.Fill();
        _receiverB.Width = Dim.Fill();
        _receiverA.Height = _receiverB.Height = wide ? 5 : sectionRow + 2;
        var firstCardWidth = wide ? (width - 1) / 2 - 2 : width;
        var secondCardWidth = wide ? width - (width - 1) / 2 - 3 : width;
        PlaceReceiver(firstCardWidth, sectionRow, wide, _idA, _labelA, ReadyA);
        PlaceReceiver(secondCardWidth, sectionRow, wide, _idB, _labelB, ReadyB);

        _session.Y = Pos.Bottom(_receiverB);
        _session.Height = wide ? 4 : sectionRow + 2;
        var nameWidth = Math.Max(1, innerWidth - 15);
        _sessionName.Place(0, sectionRow, nameWidth, 7);
        _grid.Place(nameWidth + 1, sectionRow, 14, 5);
        var durationWidth = Math.Min(26, innerWidth / 2);
        var outputWidth = Math.Max(1, innerWidth - durationWidth - 1);
        _output.Place(0, sectionRow + 1, outputWidth, 7);
        _duration.Place(outputWidth + 1, sectionRow + 1, durationWidth, 9);
        _discovery.Y = Pos.Bottom(_session);
        _discovery.Height = Dim.Fill(3);
    }

    private static void PlaceReceiver(int width, int row, bool wide, Field id, Field label, Label status)
    {
        var idWidth = wide ? width : width / 2;
        id.Place(0, row, idWidth, 6);
        label.Place(wide ? 0 : idWidth + 1, wide ? row + 1 : row, wide ? width : width - idWidth - 1, 8);
        status.Y = row + (wide ? 2 : 1);
    }

    private sealed class Field
    {
        private readonly Label _label;

        public Field(View owner, string label, string value)
        {
            _label = Line(0, 0, label);
            Input = new TextField { Text = value };
            DashboardTheme.Apply(Input, DashboardTheme.Input);
            owner.Add(_label, Input);
        }

        public TextField Input { get; }

        public void Place(int x, int y, int width, int labelWidth)
        {
            _label.X = x;
            _label.Y = y;
            _label.Width = labelWidth;
            Input.X = x + labelWidth;
            Input.Y = y;
            Input.Width = Math.Max(1, width - labelWidth);
        }
    }
}
