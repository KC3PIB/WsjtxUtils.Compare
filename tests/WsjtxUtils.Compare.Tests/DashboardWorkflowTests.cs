using Microsoft.VisualStudio.TestTools.UnitTesting;
using WsjtxUtils.Compare.Common;
using WsjtxUtils.Compare.Common.Settings;
using WsjtxUtils.Compare.ConsoleApp;
using WsjtxUtils.WsjtxMessages.Messages;

namespace WsjtxUtils.Compare.Tests;

[TestClass]
public sealed class DashboardWorkflowTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 7, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);

    [TestMethod]
    public async Task DiscoveryRequiresFreshStatusAfterReceiverTimeout()
    {
        var timeout = TimeSpan.FromSeconds(15);
        var discovery = new ReceiverDiscovery(timeout);
        var status = new Status { Id = "A", DialFrequencyInHz = 7_074_000, Mode = "FT8", Transmitting = true };
        await discovery.Observe(new SessionEvent(Start, "A", "endpoint-a", Status: status));
        var heartbeat = new Heartbeat("A", "3.0.2-fixture", "");
        await discovery.Observe(new SessionEvent(Start.AddSeconds(10), "A", "endpoint-a", Heartbeat: heartbeat));
        var active = discovery.Snapshot(Start.AddSeconds(10)).Single();
        Assert.IsNotNull(active.Tuning);
        Assert.IsTrue(active.Transmitting);

        await discovery.Observe(new SessionEvent(Start.AddSeconds(25), "A", "endpoint-a", Heartbeat: heartbeat));
        var revived = discovery.Snapshot(Start.AddSeconds(25)).Single();
        Assert.AreEqual(Start.AddSeconds(25), revived.LastSeen);
        Assert.IsNull(revived.Tuning);
        Assert.IsFalse(revived.Transmitting);

        status.Transmitting = false;
        await discovery.Observe(new SessionEvent(Start.AddSeconds(26), "A", "endpoint-a", Status: status));
        var refreshed = discovery.Snapshot(Start.AddSeconds(26)).Single();
        Assert.IsNotNull(refreshed.Tuning);
        Assert.IsFalse(refreshed.Transmitting);
    }

    [TestMethod]
    public async Task StopDrainsCaptureAndCanCancelOnlyAfterReportingBegins()
    {
        using var workflow = new DashboardWorkflow(CancellationToken.None);
        var monitor = new CaptureMonitor(new CompareSettings());
        var captureStopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var startReport = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reporting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        workflow.StartCapture(monitor, async (capture, report) =>
        {
            using var registration = capture.Register(() => captureStopped.TrySetResult());
            await startReport.Task.WaitAsync(Deadline);
            monitor.BeginReport(Start.AddSeconds(25));
            reporting.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, report);
        });

        Assert.IsTrue(workflow.CanStop);
        Assert.AreEqual(DashboardStop.Capture, workflow.RequestStop());
        await captureStopped.Task.WaitAsync(Deadline);
        Assert.IsFalse(workflow.CanStop);
        Assert.AreEqual(DashboardStop.None, workflow.RequestStop());
        startReport.SetResult();
        await reporting.Task.WaitAsync(Deadline);
        Assert.IsTrue(workflow.CanStop);
        Assert.AreEqual(DashboardStop.Report, workflow.RequestStop());
        await workflow.DrainAsync().WaitAsync(Deadline).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Assert.AreEqual(new DashboardCompletion(DashboardWorkKind.Capture, true, null), workflow.TakeCompletion(Start.AddSeconds(30)));
        Assert.IsFalse(workflow.IsBusy);
        Assert.IsFalse(workflow.CanStop);
    }

    [TestMethod]
    public async Task TimedCaptureAllowsCancelingReportWithoutStoppingCaptureAgain()
    {
        using var workflow = new DashboardWorkflow(CancellationToken.None);
        var monitor = new CaptureMonitor(new CompareSettings());
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        workflow.StartCapture(monitor, async (capture, report) =>
        {
            monitor.BeginReport(Start);
            started.SetResult(capture);
            await Task.Delay(Timeout.InfiniteTimeSpan, report);
        });
        var captureToken = await started.Task.WaitAsync(Deadline);

        Assert.AreEqual(DashboardStop.Report, workflow.RequestStop());
        Assert.IsFalse(captureToken.IsCancellationRequested);
        await workflow.DrainAsync().WaitAsync(Deadline).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Assert.IsTrue(workflow.TakeCompletion(Start)!.Value.Canceled);
    }

    [TestMethod]
    public async Task ExitFinishesAnActiveReportUntilRequestedAgain()
    {
        using var workflow = new DashboardWorkflow(CancellationToken.None);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        workflow.StartRebuild(async report =>
        {
            started.SetResult(report);
            await Task.Delay(Timeout.InfiniteTimeSpan, report);
        });
        var token = await started.Task.WaitAsync(Deadline);

        Assert.IsTrue(workflow.RequestExit());
        Assert.IsTrue(workflow.IsExiting);
        Assert.IsFalse(token.IsCancellationRequested);
        Assert.IsFalse(workflow.RequestExit());
        Assert.IsTrue(token.IsCancellationRequested);
        await workflow.DrainAsync().WaitAsync(Deadline).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Assert.AreEqual(new DashboardCompletion(DashboardWorkKind.Rebuild, true, null), workflow.TakeCompletion(Start));
        Assert.ThrowsExactly<InvalidOperationException>(() => workflow.StartSave(() => Task.CompletedTask));
    }
}
