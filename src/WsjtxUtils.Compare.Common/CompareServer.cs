using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WsjtxUtils.Compare.Common.Settings;

namespace WsjtxUtils.Compare.Common;

public sealed class CompareServer
{
    private readonly CompareSettings _settings;
    private readonly ILogger<CompareServer> _logger;

    public CompareServer(CompareSettings settings, ILoggerFactory? loggerFactory = null)
    {
        _settings = settings;
        _settings.Validate();
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<CompareServer>();
    }

    public Task RunAsync(CancellationToken cancellationToken, CancellationToken reportCancellation = default)
        => RunAsync(null, cancellationToken, reportCancellation);

    internal async Task RunAsync(CaptureMonitor? monitor, CancellationToken cancellationToken, CancellationToken reportCancellation)
    {
        var socket = await CapturePreflight.OpenAsync(_settings, _logger, cancellationToken).ConfigureAwait(false);
        await RunAsync(socket, TimeProvider.System, cancellationToken, reportCancellation, monitor).ConfigureAwait(false);
    }

    internal async Task RunAsync(Socket socket, TimeProvider clock, CancellationToken cancellationToken,
        CancellationToken reportCancellation = default, CaptureMonitor? monitor = null)
    {
        (string Directory, DateTimeOffset Ended, DateTimeOffset WrittenAt) capture;
        var diagnostics = monitor?.Diagnostics ?? new CaptureDiagnostics();
        try
        {
            using (socket)
                capture = await CaptureAsync(socket, clock, cancellationToken, monitor, diagnostics).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            diagnostics.FailJournal();
            throw new IOException($"The capture journal could not be written in '{_settings.OutputDirectory}'. Check free space and permissions. {ex.Message}", ex);
        }

        var stats = diagnostics.Snapshot();
        _logger.LogInformation("UDP capture: {Received} received, {Accepted} accepted, {Rejected} rejected, {EndpointConflicts} endpoint conflicts, {SocketRetries} socket retries.",
            stats.Received, stats.Accepted, stats.Rejected, stats.EndpointConflicts, stats.SocketRetries);
        var directory = capture.Directory;
        monitor?.BeginReport(capture.Ended, capture.WrittenAt);
        await SessionReport.GenerateAsync(directory, cancellationToken: reportCancellation).ConfigureAwait(false);
        _logger.LogInformation("Report written to {ReportPath}", Path.Combine(directory, SessionReport.FileName));
    }

    private async Task<(string Directory, DateTimeOffset Ended, DateTimeOffset WrittenAt)> CaptureAsync(Socket socket, TimeProvider clock, CancellationToken cancellationToken,
        CaptureMonitor? monitor, CaptureDiagnostics diagnostics)
    {
        var startedAt = clock.GetUtcNow();
        var id = Guid.NewGuid().ToString("N")[..8];
        var name = FormattableString.Invariant($"{startedAt:yyyyMMdd-HHmmss'Z'}-{id}");
        var directory = Path.GetFullPath(Path.Combine(_settings.OutputDirectory, name));
        Directory.CreateDirectory(directory);

        var senders = new Dictionary<string, (string Endpoint, DateTimeOffset At)>(StringComparer.Ordinal);
        var receiverTimeout = TimeSpan.FromSeconds(_settings.ReceiverTimeoutSeconds);
        var lastRecordedAt = startedAt;
        var journal = await SessionJournal.CreateAsync(Path.Combine(directory, SessionJournal.FileName),
            new SessionHeader(1, startedAt, _settings)).ConfigureAwait(false);
        await using (journal.ConfigureAwait(false))
        {
            _logger.LogInformation("Listening on {Endpoint} for {ReceiverA} and {ReceiverB}.",
                socket.LocalEndPoint, _settings.ReceiverA.Id, _settings.ReceiverB.Id);
            _logger.LogInformation("Capturing to {Directory}", directory);
            _logger.LogInformation("Press Ctrl+C to stop capture and generate the report.");

            var duration = _settings.CaptureDuration;
            var readyAt = monitor is null ? startedAt : clock.GetUtcNow();
            using var timer = duration is { } limit ? new CancellationTokenSource(limit, clock) : null;
            using var stop = timer is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
            monitor?.BeginCapture(startedAt, directory, socket.LocalEndPoint!.ToString()!, readyAt + duration, readyAt);
            if (duration is { } planned)
                _logger.LogInformation("Capture will stop after {Duration} and generate the report.", planned);
            await CaptureListener.RunAsync(socket, RecordAsync, clock, startedAt, _logger, stop?.Token ?? cancellationToken,
                diagnostics: diagnostics)
                .ConfigureAwait(false);
            var now = clock.GetUtcNow();
            var endedAt = now < lastRecordedAt ? lastRecordedAt : now;
            await journal.WriteAsync(new SessionEvent(endedAt, Ended: true, Transport: diagnostics.Snapshot())).ConfigureAwait(false);
            return (directory, endedAt, monitor is null ? endedAt : clock.GetUtcNow());

            async ValueTask RecordAsync(SessionEvent entry)
            {
                if (entry.Id != _settings.ReceiverA.Id && entry.Id != _settings.ReceiverB.Id)
                {
                    diagnostics.RejectUnexpectedReceiver();
                    return;
                }

                var hasActiveSender = senders.TryGetValue(entry.Id, out var sender) &&
                    entry.At - sender.At < receiverTimeout;
                if (hasActiveSender && entry.Endpoint != sender.Endpoint)
                {
                    diagnostics.RejectEndpointConflict();
                    entry = entry with { ConflictingEndpoint = true };
                }
                else if (entry.Closed)
                    senders.Remove(entry.Id);
                else
                    senders[entry.Id] = (entry.Endpoint, entry.At);

                await journal.WriteAsync(entry).ConfigureAwait(false);
                if (!entry.ConflictingEndpoint)
                    diagnostics.Accept();
                lastRecordedAt = entry.At;
                monitor?.Observe(entry, clock.GetUtcNow());
            }
        }
    }
}
