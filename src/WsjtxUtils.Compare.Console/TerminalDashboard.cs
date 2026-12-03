using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using WsjtxUtils.Compare.Common;
using WsjtxUtils.Compare.Common.Settings;

namespace WsjtxUtils.Compare.ConsoleApp;

internal sealed class TerminalDashboard : Window
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(500);
    private readonly IApplication _app;
    private readonly CompareSettings _settings;
    private readonly CancellationToken _exitToken;
    private readonly DashboardWorkflow _workflow;
    private readonly DashboardLog _log = new();
    private readonly CancellationTokenSource _sessionScanStop = new();
    private readonly ILoggerFactory _loggerFactory;
    private readonly SetupSessionView _setup;
    private readonly LiveSessionView _live;
    private readonly View _sessions = Page();
    private readonly HelpView _help = new();
    private readonly Label _status = Line(0, 0);
    private readonly Label _sessionPath = Line(0, 0);
    private readonly ListView _sessionsList = new() { Width = Dim.Fill(), Height = Dim.Fill() };
    private readonly FrameView _sessionListFrame = DashboardTheme.Frame("Saved sessions · local time", DashboardTheme.Card);
    private readonly FrameView _sessionDetail = DashboardTheme.Frame("Selected session", DashboardTheme.Card);
    private readonly Label _selectedTitle = Line(0, 0);
    private readonly Label _selectedStatus = Line(0, 1);
    private readonly Label _selectedA = Line(0, 2);
    private readonly Label _selectedB = Line(0, 3);
    private readonly Button _setupTab;
    private readonly Button _liveTab;
    private readonly Button _sessionsTab;
    private readonly Button _helpTab;
    private readonly Button _open;
    private readonly Button _folder;
    private readonly Button _rebuild;
    private readonly Button _refresh;
    private ReceiverDiscovery? _discovery;
    private Task? _discoveryTask;
    private IPEndPoint? _discoveryEndpoint;
    private CancellationTokenSource? _discoveryStop;
    private Action? _onWorkFinished;
    private bool _refreshSessions;
    private int _loggedWarnings;
    private DiscoveredReceiver[] _receivers = [];
    private SessionListItem[] _savedSessions = [];
    private Task<SessionListItem[]>? _sessionScan;
    private string? _finishedSession;

    public TerminalDashboard(IApplication app, CompareSettings settings, CancellationToken exitToken, CancellationToken reportToken)
    {
        _app = app;
        _settings = settings;
        _exitToken = exitToken;
        _workflow = new DashboardWorkflow(reportToken);
        _loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(_log));
        Title = "WsjtxUtils.Compare";
        DashboardTheme.Apply(this, DashboardTheme.Background);
        _setup = new SetupSessionView(settings, ToggleDiscovery, () => AssignReceiver(isA: true),
            () => AssignReceiver(isA: false), Save, StartCapture);
        _live = new LiveSessionView(StopOrCancelReport);
        _setupTab = MakeButton("Set_up", 0, 0, () => Show(_setup));
        _liveTab = MakeButton("_Live", Pos.Right(_setupTab) + 1, 0, () => Show(_live));
        _sessionsTab = MakeButton("Sess_ions", Pos.Right(_liveTab) + 1, 0, () => Show(_sessions));
        _helpTab = MakeButton("_Help", Pos.Right(_sessionsTab) + 1, 0, () => Show(_help));
        var quit = MakeButton("_Quit", Pos.Right(_helpTab) + 1, 0, RequestExit);
        var shortcuts = Line(0, 1, "F1 Setup  ·  F2 Live  ·  F3 Sessions  ·  F4 Help  ·  Esc Quit");
        DashboardTheme.Apply(shortcuts, DashboardTheme.Muted);
        _status.Y = Pos.AnchorEnd(1);
        Add(_setupTab, _liveTab, _sessionsTab, _helpTab, quit, shortcuts, _setup, _live, _sessions, _help, _status);

        _open = MakeButton("_Open report", 0, Pos.AnchorEnd(1), () => OpenSelection(report: true));
        _folder = MakeButton("Open _folder", Pos.Right(_open) + 1, Pos.Top(_open), () => OpenSelection(report: false));
        _rebuild = MakeButton("Re_build", Pos.Right(_folder) + 1, Pos.Top(_open), Rebuild);
        _refresh = MakeButton("_Refresh", Pos.Right(_rebuild) + 1, Pos.Top(_open), RefreshSessions);
        DashboardTheme.Apply(_open, DashboardTheme.Primary);
        DashboardTheme.Apply(_selectedA, DashboardTheme.ReceiverA);
        DashboardTheme.Apply(_selectedB, DashboardTheme.ReceiverB);
        _sessionsList.SetSource(new ObservableCollection<string>());
        _sessionsList.ValueChanged += (_, _) => ShowSessionDetails();
        _sessionListFrame.Add(_sessionsList);
        _sessionDetail.CanFocus = false;
        _sessionDetail.Add(_selectedTitle, _selectedStatus, _selectedA, _selectedB);
        _sessions.Add(_sessionPath, _sessionListFrame, _sessionDetail, _open, _folder, _rebuild, _refresh);
        _sessions.ViewportChanged += (_, _) => ArrangeSessions();
        ArrangeSessions();

        _app.Keyboard.KeyDown += HandleKey;
        Show(_setup);
        SetStatus("Tab to move · Enter to activate");
        _app.AddTimeout(RefreshInterval, Update);
        UpdateReadiness(DateTimeOffset.UtcNow);
        UpdateButtons();
    }

    private void HandleKey(object? sender, Key key)
    {
        if (key == Key.F1 || key == Key.U.WithAlt)
            Show(_setup);
        else if (key == Key.F2 || key == Key.L.WithAlt)
            Show(_live);
        else if (key == Key.F3 || key == Key.I.WithAlt)
            Show(_sessions);
        else if (key == Key.F4 || key == Key.H.WithAlt)
            Show(_help);
        else if (key == Key.Esc || key == Key.Q.WithCtrl)
            RequestExit();
        else
            return;
        key.Handled = true;
    }

    public static async Task RunAsync(CompareSettings settings, CancellationToken exitToken, CancellationToken reportToken)
    {
        using IApplication app = Application.Create().Init();
        using var window = new TerminalDashboard(app, settings, exitToken, reportToken);
        try
        {
            app.Run(window);
        }
        finally
        {
            await window.DrainAsync().ConfigureAwait(false);
        }
    }

    private static View Page() => new() { Y = 2, Width = Dim.Fill(), Height = Dim.Fill(1), CanFocus = true };

    internal static Label Line(int x, int y, string text = "") =>
        new() { X = x, Y = y, Text = text, Width = Dim.Fill(), Height = 1 };

    internal static Button MakeButton(string text, Pos x, Pos y, Action action)
    {
        var button = new Button { Text = text, X = x, Y = y, ShadowStyle = ShadowStyles.None };
        button.Accepted += (_, _) => action();
        return button;
    }

    private void SetStatus(string text, Scheme? tone = null)
    {
        _status.Text = DisplayText(text);
        DashboardTheme.Apply(_status, tone ?? DashboardTheme.Muted);
    }

    private void Show(View page)
    {
        _setup.Visible = page == _setup;
        _live.Visible = page == _live;
        _sessions.Visible = page == _sessions;
        _help.Visible = page == _help;
        DashboardTheme.Apply(_setupTab, _setup.Visible ? DashboardTheme.Primary : DashboardTheme.Background);
        DashboardTheme.Apply(_liveTab, _live.Visible ? DashboardTheme.Primary : DashboardTheme.Background);
        DashboardTheme.Apply(_sessionsTab, _sessions.Visible ? DashboardTheme.Primary : DashboardTheme.Background);
        DashboardTheme.Apply(_helpTab, _help.Visible ? DashboardTheme.Primary : DashboardTheme.Background);
        page.SetFocus();
        if (page == _sessions)
        {
            _refreshSessions = true;
            RefreshSessions();
            ShowSessionDetails();
        }
    }

    private bool Update()
    {
        if (_exitToken.IsCancellationRequested && !_workflow.IsExiting)
            RequestExit();
        if (_workflow.IsExiting && !_workflow.IsBusy && _discoveryTask is null)
        {
            _app.RequestStop();
            return false;
        }

        if (!_workflow.IsBusy)
        {
            var now = DateTimeOffset.UtcNow;
            UpdateDiscovery(now);
            if (_setup.Visible)
                UpdateReadiness(now);
        }
        UpdateWork();

        var renderedAt = DateTimeOffset.UtcNow;
        if ((_workflow.IsCapturing || _live.Visible) && _workflow.Snapshot(renderedAt) is { } progress)
        {
            if (_live.Visible)
                _live.RenderCapture(progress.Capture, progress.At, _workflow.IsCapturing, _workflow.IsStoppingCapture);
            if (progress.Capture.Started is not null && _status.Text == "Starting capture…")
                SetStatus("Live activity is counted before report pairing.");
        }

        if (_loggedWarnings != _log.Count)
        {
            _loggedWarnings = _log.Count;
            SetStatus(_log.Last ?? "", DashboardTheme.Warning);
        }

        UpdateSessions();
        if (_refreshSessions && !_workflow.IsBusy && !_workflow.IsExiting && _sessionScan is null)
            RefreshSessions();
        UpdateButtons();
        return true;
    }

    private void UpdateButtons()
    {
        var editable = !_workflow.IsBusy && !_workflow.IsExiting;
        var idA = _setup.IdA.Text;
        var idB = _setup.IdB.Text;
        var validSettings = editable && GetEndpoint() is not null && !string.IsNullOrWhiteSpace(idA)
            && !string.IsNullOrWhiteSpace(idB) && idA != idB;
        _setup.SetEditable(editable, SelectedReceiver() is not null, validSettings);
        var session = _sessionScan is null ? SelectedSession() : null;
        _open.Enabled = session?.ReportReady == true;
        _folder.Enabled = session is not null;
        _rebuild.Enabled = editable && session is not null;
        _refresh.Enabled = editable && _sessionScan is null;
        _live.StopEnabled = _workflow.CanStop;
    }

    private void ToggleDiscovery()
    {
        if (_workflow.IsBusy || _workflow.IsExiting)
            return;
        if (_discoveryStop is { IsCancellationRequested: false })
        {
            _discoveryStop.Cancel();
            return;
        }
        if (_discoveryTask is not null)
            return;
        try
        {
            var endpoint = ReadEndpoint();
            _discoveryEndpoint = endpoint;
            _discovery = new ReceiverDiscovery(TimeSpan.FromSeconds(_settings.ReceiverTimeoutSeconds));
            _discoveryStop = new CancellationTokenSource();
            var discovery = _discovery;
            var token = _discoveryStop.Token;
            _discoveryTask = Task.Run(() => discovery.ListenAsync(endpoint.Address, endpoint.Port, _loggerFactory.CreateLogger<ReceiverDiscovery>(), token));
            _setup.Detect.Text = "Stop _detect";
            _setup.DiscoveryHint.Text = $"Listening at {endpoint}. Waiting for WSJT-X traffic…";
            SetStatus("Use the discovered IDs to assign receivers A and B.");
        }
        catch (ArgumentException error)
        {
            SetStatus(error.Message, DashboardTheme.Error);
        }
    }

    private void UpdateDiscovery(DateTimeOffset now)
    {
        if (_discoveryTask is { IsCompleted: true } finished)
        {
            SetStatus(finished.Exception?.GetBaseException().Message ?? "Receiver detection stopped.");
            ForgetDiscovery();
            _setup.DiscoveryHint.Text = "Detection stopped. Select Detect to listen again.";
        }
        var found = _discovery?.Snapshot(now) ?? [];
        var selected = SelectedReceiver();
        var listChanged = found.Length != _receivers.Length || !found.Zip(_receivers).All(pair =>
            pair.First with { LastSeen = default } == pair.Second with { LastSeen = default });
        _receivers = found;
        if (!listChanged)
            return;

        LoadList(_setup.Receivers, found.Select(r => r.Tuning is { } tuning
            ? $"{r.Id}  ·  {DescribeTuning(tuning)}  ·  {r.Endpoint}"
            : $"{r.Id}  ·  {r.Endpoint}"), Array.FindIndex(found, r => r.Id == selected?.Id && r.Endpoint == selected?.Endpoint));
        _setup.DiscoveryHint.Text = _discoveryTask is not null
            ? found.Length == 0 ? "Waiting for WSJT-X traffic…" : "Select a WSJT-X ID, then assign it to A or B."
            : "Showing recently detected IDs. Select Detect to listen again.";
    }

    private DiscoveredReceiver? SelectedReceiver() => _setup.Receivers.SelectedItem is int index &&
        index >= 0 && index < _receivers.Length ? _receivers[index] : null;

    private void AssignReceiver(bool isA)
    {
        if (SelectedReceiver() is { } receiver)
        {
            (isA ? _setup.IdA : _setup.IdB).Text = receiver.Id;
            UpdateReadiness(DateTimeOffset.UtcNow);
        }
    }

    private void UpdateReadiness(DateTimeOffset now)
    {
        var detectionActive = _discoveryTask is { IsCompleted: false } &&
            _discoveryStop is { IsCancellationRequested: false };
        var endpoint = GetEndpoint();
        var endpointMatches = endpoint is not null && endpoint.Equals(_discoveryEndpoint);
        var timeout = TimeSpan.FromSeconds(Math.Max(1, _settings.ReceiverTimeoutSeconds));
        var a = Preview("A", _setup.IdA.Text, now, endpointMatches, timeout, _setup.ReadyA);
        var b = Preview("B", _setup.IdB.Text, now, endpointMatches, timeout, _setup.ReadyB);
        var (message, ready) = (a, b) switch
        {
            _ when endpoint is null => ("Enter a numeric listen IP and a UDP port from 1 to 65535.", false),
            _ when string.IsNullOrWhiteSpace(_setup.IdA.Text) || string.IsNullOrWhiteSpace(_setup.IdB.Text) =>
                ("Enter or detect a WSJT-X ID for each receiver.", false),
            _ when _setup.IdA.Text == _setup.IdB.Text => ("Assign two distinct WSJT-X IDs.", false),
            _ when !detectionActive => ("Run Detect to verify receiver readiness.", false),
            _ when !endpointMatches => ("UDP destination changed. Stop and restart Detect.", false),
            ({ Transmitting: true }, _) => ("Receiver A is transmitting.", false),
            (_, { Transmitting: true }) => ("Receiver B is transmitting.", false),
            ({ Tuning: { IsSupported: true } first }, { Tuning: { IsSupported: true } second }) when first == second =>
                ("Ready · both receivers report matching tuning.", true),
            ({ Tuning: { IsSupported: true } first }, { Tuning: { IsSupported: true } second }) =>
                (TuningMismatch(first, second), false),
            _ => ("Waiting for current tuning from both receivers.", false)
        };
        _setup.ShowReadiness(message, ready, endpoint?.Address);
    }

    private DiscoveredReceiver? Preview(string side, string id, DateTimeOffset now, bool endpointMatches,
        TimeSpan timeout, Label line)
    {
        DiscoveredReceiver? newest = null;
        var sources = 0;
        foreach (var source in _receivers)
        {
            if (!endpointMatches || source.Id != id)
                continue;
            if (newest is null || source.LastSeen > newest.Value.LastSeen)
                newest = source;
            if (now - source.LastSeen < timeout)
                sources++;
        }

        if (newest is not { } last)
        {
            line.Text = $"{side} · Waiting for traffic";
            return null;
        }
        var age = Math.Max(0, (int)(now - last.LastSeen).TotalSeconds);
        var state = sources > 1 ? "ID used by multiple senders"
            : sources == 0 ? "Stale"
            : last.Transmitting ? "Transmitting"
            : last.Tuning is { } tuning ? DescribeTuning(tuning) : "Waiting for status";
        line.Text = $"{side} · {state} · {age}s ago";
        return sources == 1 ? last : null;
    }

    internal static string DescribeTuning(Tuning tuning) =>
        $"{Radio.Band(tuning.DialHz)} {DisplayText(tuning.Mode)} · {tuning.DialHz:N0} Hz";

    internal static string TuningMismatch(Tuning a, Tuning b)
    {
        if (a.DialHz != b.DialHz)
            return $"Tuning differs · A {a.DialHz:N0} Hz · B {b.DialHz:N0} Hz";
        if (a.Mode != b.Mode)
            return $"Modes differ · A {DisplayText(a.Mode)} · B {DisplayText(b.Mode)}";
        return "Tuning differs · check submode, period and fast mode.";
    }

    private IPEndPoint? GetEndpoint() => IPAddress.TryParse(_setup.Address.Text.Trim(), out var address) &&
        int.TryParse(_setup.Port.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) &&
        port is >= 1 and <= 65535 ? new IPEndPoint(address, port) : null;

    private IPEndPoint ReadEndpoint() => GetEndpoint() ??
        throw new ArgumentException("Enter a numeric listen address and a UDP port from 1 to 65535.");

    private CompareSettings ReadSettings()
    {
        var endpoint = ReadEndpoint();
        var durationText = _setup.Duration.Text.Trim();
        if (!TimeSpan.TryParseExact(durationText, "c", CultureInfo.InvariantCulture, out var duration) && durationText.Length > 0)
            throw new ArgumentException("Enter a duration as HH:MM:SS, optionally with days, or leave Duration blank.");
        _settings.CaptureDuration = durationText.Length == 0 ? null : duration;
        _settings.Server.Address = endpoint.Address.ToString();
        _settings.Server.Port = endpoint.Port;
        _settings.ReceiverA.Id = _setup.IdA.Text;
        _settings.ReceiverA.Label = _setup.LabelA.Text.Trim();
        _settings.ReceiverB.Id = _setup.IdB.Text;
        _settings.ReceiverB.Label = _setup.LabelB.Text.Trim();
        _settings.SessionLabel = _setup.SessionName.Text.Trim();
        _settings.StationGrid = _setup.Grid.Text.Trim().ToUpperInvariant();
        _settings.OutputDirectory = _setup.Output.Text.Trim();
        _settings.Validate();
        _settings.OutputDirectory = Path.GetFullPath(_settings.OutputDirectory);
        _setup.Output.Text = _settings.OutputDirectory;
        return _settings;
    }

    private void Save()
    {
        if (_workflow.IsBusy || _workflow.IsExiting)
            return;
        try
        {
            var settings = ReadSettings();
            _workflow.StartSave(() => TuiProfile.SaveAsync(settings, _exitToken));
            BeginWork("Saving profile…", () => SetStatus($"Profile saved to {TuiProfile.FilePath}"));
        }
        catch (ArgumentException error)
        {
            SetStatus(error.Message, DashboardTheme.Error);
        }
    }

    private void StartCapture()
    {
        if (_workflow.IsBusy || _workflow.IsExiting)
            return;
        try
        {
            var settings = ReadSettings();
            var monitor = new CaptureMonitor(settings);
            var discovery = _discoveryTask;
            _discoveryStop?.Cancel();
            _live.Starting();
            _workflow.StartCapture(monitor, async (captureToken, reportToken) =>
            {
                if (discovery is not null)
                    await discovery.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                await new CompareServer(settings, _loggerFactory).RunAsync(monitor, captureToken, reportToken)
                    .ConfigureAwait(false);
            });
            BeginWork("Starting capture…", () =>
            {
                _finishedSession = _workflow.Snapshot(DateTimeOffset.UtcNow)?.Capture.Directory;
                SetStatus("Report ready.", DashboardTheme.Good);
                if (!_workflow.IsExiting)
                    Show(_sessions);
            });
            Show(_live);
        }
        catch (ArgumentException error)
        {
            SetStatus(error.Message, DashboardTheme.Error);
        }
    }

    private void StopOrCancelReport()
    {
        switch (_workflow.RequestStop())
        {
            case DashboardStop.Capture:
                SetStatus("Stopping capture and saving the report…");
                break;
            case DashboardStop.Report:
                SetStatus("Canceling report generation…");
                break;
        }
    }

    private void ArrangeSessions()
    {
        var width = _sessions.Viewport.Width;
        var wide = width >= 94;
        _sessionListFrame.Y = 1;
        _sessionListFrame.Width = wide ? (width * 3 / 5) : Dim.Fill();
        _sessionListFrame.Height = Dim.Fill(wide ? 1 : 7);
        _sessionDetail.X = wide ? Pos.Right(_sessionListFrame) + 1 : 0;
        _sessionDetail.Y = wide ? Pos.Top(_sessionListFrame) : Pos.Bottom(_sessionListFrame);
        _sessionDetail.Width = Dim.Fill();
        _sessionDetail.Height = wide ? Dim.Fill(1) : 6;
    }

    private void ShowSessionDetails()
    {
        var selected = SelectedSession();
        _selectedTitle.Text = selected is null ? "No session selected" : DisplayText(selected.Title);
        _selectedStatus.Text = selected is null ? "" : $"{selected.ReportState} · {selected.LocalStart}";
        _selectedA.Text = selected is null ? "" : $"A · {DisplayText(selected.ReceiverA ?? "Receiver details unavailable")}";
        _selectedB.Text = selected is null ? "" : $"B · {DisplayText(selected.ReceiverB ?? "Receiver details unavailable")}";
        DashboardTheme.Apply(_selectedStatus, selected?.ReportReady == true ? DashboardTheme.Good : DashboardTheme.Warning);
    }

    private void RefreshSessions()
    {
        if (_workflow.IsBusy || _workflow.IsExiting || _sessionScan is not null)
        {
            _refreshSessions = true;
            return;
        }
        _refreshSessions = false;
        try
        {
            var path = Path.GetFullPath(_setup.Output.Text.Trim());
            _sessionPath.Text = $"Sessions in {DisplayText(path)}";
            var token = _sessionScanStop.Token;
            _sessionScan = Task.Run(() => SessionListItem.ReadDirectoryAsync(path, token));
        }
        catch (Exception error) when (IsUserError(error))
        {
            SetStatus(error.Message, DashboardTheme.Error);
        }
        UpdateButtons();
    }

    private void UpdateSessions()
    {
        if (_sessionScan is not { IsCompleted: true } scan)
            return;
        _sessionScan = null;
        if (_workflow.IsExiting || _refreshSessions)
        {
            _ = scan.Exception;
            return;
        }
        if (!scan.IsCompletedSuccessfully)
        {
            var message = scan.Exception?.GetBaseException().Message ?? "Reading sessions canceled.";
            if (_sessions.Visible)
                SetStatus(message);
            return;
        }

        var selected = _finishedSession ?? SelectedSession()?.Directory;
        _savedSessions = scan.GetAwaiter().GetResult();
        var index = Array.FindIndex(_savedSessions, item => item.Directory == selected);
        var justFinished = _finishedSession is not null && index >= 0;
        _finishedSession = null;
        if (index < 0)
            index = Array.FindIndex(_savedSessions, item => item.ReportReady);
        LoadList(_sessionsList, _savedSessions.Select(item => item.RowText), index);
        ShowSessionDetails();
        if (_sessions.Visible && _savedSessions.Length == 0)
            SetStatus("No saved sessions in this folder.");
        UpdateButtons();
        if (justFinished && _open.Enabled && _sessions.Visible)
            _open.SetFocus();
    }

    private SessionListItem? SelectedSession() => _sessionsList.SelectedItem is int index &&
        index >= 0 && index < _savedSessions.Length ? _savedSessions[index] : null;

    private void OpenSelection(bool report)
    {
        if (_sessionScan is not null || SelectedSession() is not { Directory: var directory })
            return;
        var path = report ? Path.Combine(directory, SessionReport.FileName) : directory;
        if (report && !File.Exists(path))
        {
            SetStatus("This session has no HTML report yet. Select Rebuild.");
            return;
        }
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception error) when (IsUserError(error))
        {
            SetStatus($"Could not open {path}: {error.Message}");
        }
    }

    private void Rebuild()
    {
        if (_workflow.IsBusy || _workflow.IsExiting || _sessionScan is not null || SelectedSession() is not { Directory: var directory })
            return;
        _live.Rebuilding(directory);
        _workflow.StartRebuild(token => SessionReport.GenerateAsync(directory, cancellationToken: token));
        BeginWork("Rebuilding saved report…", () =>
        {
            _live.ShowState("Report ready.");
            SetStatus("Report ready.", DashboardTheme.Good);
            _finishedSession = directory;
            if (!_workflow.IsExiting)
                Show(_sessions);
        });
        Show(_live);
    }

    private static void LoadList(ListView view, IEnumerable<string> names, int selected)
    {
        view.SetSource(new ObservableCollection<string>(names));
        if (view.Source?.Count > 0)
        {
            view.SelectedItem = Math.Max(0, selected);
            view.EnsureSelectedItemVisible();
        }
    }

    private void BeginWork(string message, Action onFinished)
    {
        SetStatus(message);
        _onWorkFinished = onFinished;
        UpdateButtons();
    }

    private void UpdateWork()
    {
        if (_workflow.TakeCompletion(DateTimeOffset.UtcNow) is not { } done)
            return;
        if (done.Kind == DashboardWorkKind.Capture)
        {
            ForgetDiscovery();
            _setup.DiscoveryHint.Text = "Select Detect to refresh the receiver list.";
        }

        var onFinished = _onWorkFinished;
        _onWorkFinished = null;
        if (done.Canceled)
        {
            SetStatus("Canceled. Saved journals can be reported from Sessions.");
            if (done.Kind == DashboardWorkKind.Rebuild)
                _live.ShowState("Report canceled.");
        }
        else if (done.Error is { } error)
        {
            SetStatus(error.Message, DashboardTheme.Error);
            if (done.Kind == DashboardWorkKind.Rebuild && _live.Visible)
                _live.ShowState("Report generation failed.");
        }
        else
            onFinished?.Invoke();
    }

    private void RequestExit()
    {
        if (!_workflow.RequestExit())
            return;
        _discoveryStop?.Cancel();
        _sessionScanStop.Cancel();
        SetStatus(_workflow.IsBusy ? "Finishing current work before closing…" : "Closing…");
    }

    private async Task DrainAsync()
    {
        _app.Keyboard.KeyDown -= HandleKey;
        if (!_workflow.IsExiting)
            RequestExit();
        try
        {
            await _workflow.DrainAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (_sessionScan is { } scan)
                    await ((Task)scan).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (_discoveryTask is not null)
                    await _discoveryTask.ConfigureAwait(false);
            }
            finally
            {
                _discoveryStop?.Dispose();
                _workflow.Dispose();
                _loggerFactory.Dispose();
                _sessionScanStop.Dispose();
            }
        }
    }

    private void ForgetDiscovery()
    {
        _discoveryStop?.Dispose();
        _discoveryStop = null;
        _discoveryTask = null;
        _setup.Detect.Text = "_Detect";
    }

    internal static string DisplayText(string text) => text.Any(char.IsControl)
        ? new string(text.Where(character => !char.IsControl(character)).ToArray())
        : text;

    private static bool IsUserError(Exception error) => error is ArgumentException or IOException or UnauthorizedAccessException
        or InvalidOperationException or Win32Exception or SocketException;
}

internal sealed class DashboardLog : ILoggerProvider, ILogger
{
    private string? _last;
    private int _count;
    public string? Last => Volatile.Read(ref _last);
    public int Count => Volatile.Read(ref _count);
    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning && logLevel < LogLevel.None;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public ILogger CreateLogger(string categoryName) => this;
    public void Dispose() { }

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
            return;
        Volatile.Write(ref _last, formatter(state, exception));
        Interlocked.Increment(ref _count);
    }
}
