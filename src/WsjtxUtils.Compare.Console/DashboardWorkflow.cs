using WsjtxUtils.Compare.Common;

namespace WsjtxUtils.Compare.ConsoleApp;

internal enum DashboardWorkKind { SaveProfile, Capture, Rebuild }
internal enum DashboardStop { None, Capture, Report }
internal readonly record struct DashboardCompletion(DashboardWorkKind Kind, bool Canceled, Exception? Error);

// The terminal thread owns transitions. Workers communicate capture progress through CaptureMonitor.
internal sealed class DashboardWorkflow(CancellationToken reportToken) : IDisposable
{
    private Task? _work;
    private DashboardWorkKind _kind;
    private CaptureMonitor? _monitor;
    private DateTimeOffset? _finishedAt;
    private CancellationTokenSource? _captureStop;
    private CancellationTokenSource? _reportStop;

    public bool IsBusy => _work is not null;
    public bool IsExiting { get; private set; }
    public bool IsCapturing => _captureStop is not null;
    public bool IsStoppingCapture => _captureStop?.IsCancellationRequested == true;
    public bool CanStop => _reportStop is { IsCancellationRequested: false } &&
        (_captureStop is { IsCancellationRequested: false } || IsReporting);

    private bool IsReporting => IsBusy && (_kind == DashboardWorkKind.Rebuild ||
        (_kind == DashboardWorkKind.Capture && _monitor?.IsReporting == true));

    public (CaptureSnapshot Capture, DateTimeOffset At)? Snapshot(DateTimeOffset now)
    {
        var at = _finishedAt ?? now;
        return _monitor is null ? null : (_monitor.Snapshot(at), at);
    }

    public void StartSave(Func<Task> save)
    {
        CheckIdle();
        Start(DashboardWorkKind.SaveProfile, save);
    }

    public void StartCapture(CaptureMonitor monitor, Func<CancellationToken, CancellationToken, Task> capture)
    {
        CheckIdle();
        _monitor = monitor;
        _finishedAt = null;
        _captureStop = new CancellationTokenSource();
        _reportStop = CancellationTokenSource.CreateLinkedTokenSource(reportToken);
        var captureToken = _captureStop.Token;
        var exportToken = _reportStop.Token;
        Start(DashboardWorkKind.Capture, () => capture(captureToken, exportToken));
    }

    public void StartRebuild(Func<CancellationToken, Task> rebuild)
    {
        CheckIdle();
        _monitor = null;
        _reportStop = CancellationTokenSource.CreateLinkedTokenSource(reportToken);
        var token = _reportStop.Token;
        Start(DashboardWorkKind.Rebuild, () => rebuild(token));
    }

    private void CheckIdle()
    {
        if (IsBusy || IsExiting)
            throw new InvalidOperationException("The dashboard is busy or closing.");
    }

    private void Start(DashboardWorkKind kind, Func<Task> work)
    {
        _kind = kind;
        // Socket binding, file setup, and report replay can do synchronous work before their first await.
        _work = Task.Run(work);
    }

    public DashboardStop RequestStop()
    {
        if (IsReporting)
        {
            if (_reportStop is not { IsCancellationRequested: false })
                return DashboardStop.None;
            _reportStop.Cancel();
            return DashboardStop.Report;
        }
        if (_captureStop is { IsCancellationRequested: false })
        {
            _captureStop.Cancel();
            return DashboardStop.Capture;
        }
        return DashboardStop.None;
    }

    public bool RequestExit()
    {
        if (IsExiting)
        {
            if (IsReporting)
                _reportStop?.Cancel();
            return false;
        }
        IsExiting = true;
        _captureStop?.Cancel();
        return true;
    }

    public DashboardCompletion? TakeCompletion(DateTimeOffset now)
    {
        if (_work is not { IsCompleted: true } work)
            return null;
        if (_kind == DashboardWorkKind.Capture)
            _finishedAt = now;
        var result = new DashboardCompletion(_kind, work.IsCanceled, work.Exception?.GetBaseException());
        ReleaseTokens();
        _work = null;
        return result;
    }

    public Task DrainAsync() => _work ?? Task.CompletedTask;

    public void Dispose() => ReleaseTokens();

    private void ReleaseTokens()
    {
        _captureStop?.Dispose();
        _captureStop = null;
        _reportStop?.Dispose();
        _reportStop = null;
    }
}
