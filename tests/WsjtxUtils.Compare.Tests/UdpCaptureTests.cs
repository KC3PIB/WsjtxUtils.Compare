using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WsjtxUtils.Compare.Common;
using WsjtxUtils.Compare.Common.Settings;
using WsjtxUtils.WsjtxMessages;
using WsjtxUtils.WsjtxMessages.Messages;

namespace WsjtxUtils.Compare.Tests;

[TestClass]
public sealed class UdpCaptureTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task PreflightRejectsOccupiedPortAndUnwritableOutputAndLeavesNoCapture()
    {
        var output = Directory.CreateTempSubdirectory("compare-preflight-test-");
        try
        {
            var settings = new CompareSettings
            {
                OutputDirectory = output.FullName,
                Server = new ServerSettings { Address = IPAddress.Loopback.ToString() }
            };

            using (var occupied = CaptureListener.Bind(IPAddress.Loopback, 0, NullLogger.Instance))
            {
                settings.Server.Port = ((IPEndPoint)occupied.LocalEndPoint!).Port;
                var error = await Assert.ThrowsExactlyAsync<IOException>(async () =>
                {
                    using var socket = await CapturePreflight.OpenAsync(settings, NullLogger.Instance, CancellationToken.None);
                });
                StringAssert.Contains(error.Message, "choose a different UDP port");
            }
            Assert.IsEmpty(output.EnumerateFileSystemInfos());

            var file = Path.Combine(output.FullName, "not-a-folder");
            await File.WriteAllTextAsync(file, "");
            settings.OutputDirectory = file;
            var outputError = await Assert.ThrowsExactlyAsync<IOException>(async () =>
            {
                using var socket = await CapturePreflight.OpenAsync(settings, NullLogger.Instance, CancellationToken.None);
            });
            StringAssert.Contains(outputError.Message, "Choose a writable folder.");

            settings.OutputDirectory = Path.Combine(output.FullName, "sessions");
            using var listener = await CapturePreflight.OpenAsync(settings, NullLogger.Instance, CancellationToken.None);
            Assert.AreEqual(settings.Server.Port, ((IPEndPoint)listener.LocalEndPoint!).Port);
            Assert.IsEmpty(Directory.EnumerateFileSystemEntries(settings.OutputDirectory));
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task CaptureSurfacesJournalCreationFailureInLiveDiagnostics()
    {
        var output = Directory.CreateTempSubdirectory("compare-journal-failure-");
        try
        {
            var file = Path.Combine(output.FullName, "not-a-folder");
            await File.WriteAllTextAsync(file, "");
            var settings = new CompareSettings { OutputDirectory = file };
            var monitor = new CaptureMonitor(settings);
            using var socket = CaptureListener.Bind(IPAddress.Loopback, 0, NullLogger.Instance);
            var error = await Assert.ThrowsExactlyAsync<IOException>(() =>
                new CompareServer(settings).RunAsync(socket, TimeProvider.System, CancellationToken.None, monitor: monitor));
            StringAssert.Contains(error.Message, "The capture journal could not be written");
            Assert.AreEqual(1L, monitor.Snapshot(DateTimeOffset.UtcNow).Transport.JournalFailures);
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FullQueueKeepsReceiptTimesAndDrainsAcceptedPacketsWhenCaptureStops(bool socketFails)
    {
        using var socket = CaptureListener.Bind(IPAddress.Loopback, 0, NullLogger.Instance);
        using var sender = new UdpClient();
        using var stop = new CancellationTokenSource();
        var destination = (IPEndPoint)socket.LocalEndPoint!;
        var clock = new ReceiptClock();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorded = new List<SessionEvent>();
        var failureInjected = false;
        var capture = CaptureListener.RunAsync(socket, RecordAsync, clock, Start, NullLogger.Instance, stop.Token,
            queueCapacity: 1);
        try
        {
            await SendAtAsync(sender, destination, clock, 1, HeartbeatPacket("A"));
            await entered.Task.WaitAsync(Deadline);
            await SendAtAsync(sender, destination, clock, 2, HeartbeatPacket("B"));
            await SendAtAsync(sender, destination, clock, 3, HeartbeatPacket("A"));
            clock.Set(60);

            if (socketFails)
            {
                socket.Dispose();
                failureInjected = true;
            }
            else
                stop.Cancel();

            Assert.IsFalse(capture.IsCompleted, "Shutdown must wait for accepted observations.");
        }
        finally
        {
            release.TrySetResult();
            if (failureInjected)
                await AssertSocketFailureAsync(capture);
            else
            {
                stop.Cancel();
                await capture.WaitAsync(Deadline);
            }
        }

        CollectionAssert.AreEqual(new[] { "A", "B", "A" }, recorded.Select(e => e.Id).ToArray());
        CollectionAssert.AreEqual(new[] { Start.AddSeconds(1), Start.AddSeconds(2), Start.AddSeconds(3) },
            recorded.Select(e => e.At).ToArray());

        async ValueTask RecordAsync(SessionEvent entry)
        {
            if (recorded.Count == 0)
            {
                entered.TrySetResult();
                await release.Task;
            }
            recorded.Add(entry);
        }
    }

    [TestMethod]
    public async Task JournalFailureInterruptsTheSocketReadAndSurfacesTheOriginalError()
    {
        using var socket = CaptureListener.Bind(IPAddress.Loopback, 0, NullLogger.Instance);
        using var sender = new UdpClient();
        using var stop = new CancellationTokenSource(Deadline);
        var clock = new ReceiptClock();
        var failure = new IOException("Journal write failed");
        var capture = CaptureListener.RunAsync(socket, _ => ValueTask.FromException(failure),
            clock, Start, NullLogger.Instance, stop.Token);

        await SendAtAsync(sender, (IPEndPoint)socket.LocalEndPoint!, clock, 1, HeartbeatPacket("A"));
        var thrown = await Assert.ThrowsExactlyAsync<IOException>(() => capture.WaitAsync(Deadline));
        Assert.AreSame(failure, thrown);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task LoopbackCaptureProducesRecoverableJournalAndLegacyCsv(bool socketFails, bool useIPv6)
    {
        if (useIPv6 && !Socket.OSSupportsIPv6)
            Assert.Inconclusive("IPv6 is unavailable on this host.");

        var address = useIPv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        var output = Directory.CreateTempSubdirectory("compare-udp-test-");
        try
        {
            using var listener = CaptureListener.Bind(address, 0, NullLogger.Instance);
            using var a = new UdpClient(address.AddressFamily);
            using var b = new UdpClient(address.AddressFamily);
            using var unexpected = new UdpClient(address.AddressFamily);
            using var stop = new CancellationTokenSource();
            var destination = (IPEndPoint)listener.LocalEndPoint!;
            var clock = new ReceiptClock();
            var capture = new CompareServer(new CompareSettings { OutputDirectory = output.FullName });
            var run = capture.RunAsync(listener, clock, stop.Token);
            var failureInjected = false;
            try
            {
                Assert.AreEqual(Start, await clock.NextReadAsync());
                await SendAtAsync(a, destination, clock, 1, StatusPacket("A", 14_074_000));
                await SendAtAsync(b, destination, clock, 2, StatusPacket("B", 14_074_000));
                await SendAtAsync(unexpected, destination, clock, 3, StatusPacket("B", 7_074_000));
                await SendAtAsync(unexpected, destination, clock, 4, HeartbeatPacket("Unknown"));
                await unexpected.SendAsync(new byte[2048], destination).AsTask().WaitAsync(Deadline);
                await SendAtAsync(unexpected, destination, clock, 5, [0xad, 0xbc, 0xcb, 0xda]);
                await SendAtAsync(a, destination, clock, 29, DecodePacket("A", -16));
                await SendAtAsync(b, destination, clock, 31, DecodePacket("B", -13));
                await SendAtAsync(b, destination, clock, 32, MessagePacket(new Close("B")));
                await SendAtAsync(unexpected, destination, clock, 33, StatusPacket("B", 14_074_000));
                await SendAtAsync(unexpected, destination, clock, 34, DecodePacket("B", -11));
                clock.Set(35);
                if (socketFails)
                {
                    listener.Dispose();
                    failureInjected = true;
                }
                else
                    stop.Cancel();
            }
            finally
            {
                if (failureInjected)
                    await AssertSocketFailureAsync(run);
                else
                {
                    stop.Cancel();
                    await run.WaitAsync(Deadline);
                }
            }

            var directory = output.GetDirectories().Single().FullName;
            var journal = Path.Combine(directory, SessionJournal.FileName);
            var lines = File.ReadAllLines(journal);
            var entries = lines.Skip(1).Select(s => JsonSerializer.Deserialize<SessionEvent>(s, SessionJournal.Json)!).ToArray();
            Assert.AreEqual(!socketFails, entries[^1].Ended);
            if (socketFails)
                Assert.IsNull(entries[^1].Transport);
            else
                Assert.AreEqual(new CaptureTransportStats(11, 7, 1, 1, 1, 1, 0, 0), entries[^1].Transport);
            CollectionAssert.AreEqual(new[] { "A", "B", "B", "A", "B", "B", "B", "B" },
                entries.Where(e => !e.Ended).Select(e => e.Id).ToArray());
            Assert.IsTrue(entries[2].ConflictingEndpoint);
            Assert.IsTrue(entries[5].Closed);
            Assert.AreNotEqual(entries[4].Endpoint, entries[7].Endpoint);
            Assert.AreEqual(Start.AddSeconds(34), entries[7].At);
            var report = Path.Combine(directory, SessionReport.FileName);
            Assert.AreEqual(!socketFails, File.Exists(report));
            if (socketFails)
                await SessionReport.GenerateAsync(directory);
            Assert.IsTrue(File.Exists(report));
            var correlated = File.ReadAllLines(Path.Combine(directory, SessionReport.CsvFileName));
            Assert.HasCount(2, correlated);
            StringAssert.Contains(correlated[1], ",-13,");
            var html = File.ReadAllText(report);
            StringAssert.Contains(html, "Decode belongs to an earlier receiver connection");
            Assert.AreEqual(!socketFails, html.Contains("UDP capture diagnostics", StringComparison.Ordinal));
            CollectionAssert.AreEqual(lines, File.ReadAllLines(journal));
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task CancelingTheExportStillDrainsCaptureAndKeepsAReplayableJournal()
    {
        var output = Directory.CreateTempSubdirectory("compare-canceled-report-");
        try
        {
            using var listener = CaptureListener.Bind(IPAddress.Loopback, 0, NullLogger.Instance);
            using var sender = new UdpClient();
            using var stopCapture = new CancellationTokenSource(Deadline);
            using var stopReport = new CancellationTokenSource();
            var destination = (IPEndPoint)listener.LocalEndPoint!;
            var clock = new ReceiptClock();
            var capture = new CompareServer(new CompareSettings { OutputDirectory = output.FullName });
            var run = capture.RunAsync(listener, clock, stopCapture.Token, stopReport.Token);
            try
            {
                Assert.AreEqual(Start, await clock.NextReadAsync());
                await SendAtAsync(sender, destination, clock, 1, HeartbeatPacket("A"));
            }
            finally
            {
                stopReport.Cancel();
                stopCapture.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(() => run.WaitAsync(Deadline));
            }

            var directory = output.GetDirectories().Single().FullName;
            var journal = Path.Combine(directory, SessionJournal.FileName);
            var lines = await File.ReadAllLinesAsync(journal);
            Assert.HasCount(3, lines);
            Assert.IsTrue(JsonSerializer.Deserialize<SessionEvent>(lines[^1], SessionJournal.Json)!.Ended);
            Assert.IsFalse(File.Exists(Path.Combine(directory, SessionReport.FileName)));
            await SessionReport.GenerateAsync(directory);
            Assert.IsTrue(File.Exists(Path.Combine(directory, SessionReport.FileName)));
            CollectionAssert.AreEqual(lines, await File.ReadAllLinesAsync(journal));
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task CaptureDeadlineWritesAClosedJournalAndReport()
    {
        var output = Directory.CreateTempSubdirectory("compare-timed-capture-");
        try
        {
            var settings = new CompareSettings
            {
                CaptureDuration = TimeSpan.FromSeconds(1),
                OutputDirectory = output.FullName
            };
            using var socket = CaptureListener.Bind(IPAddress.Loopback, 0, NullLogger.Instance);
            var monitor = new CaptureMonitor(settings);
            await new CompareServer(settings).RunAsync(socket, TimeProvider.System, CancellationToken.None,
                monitor: monitor).WaitAsync(Deadline);

            var folder = output.GetDirectories().Single().FullName;
            var journal = await File.ReadAllLinesAsync(Path.Combine(folder, SessionJournal.FileName));
            Assert.IsTrue(JsonSerializer.Deserialize<SessionEvent>(journal[^1], SessionJournal.Json)!.Ended);
            Assert.IsTrue(File.Exists(Path.Combine(folder, SessionReport.FileName)));
            Assert.IsTrue(File.Exists(Path.Combine(folder, SessionReport.CsvFileName)));
            var snapshot = monitor.Snapshot(DateTimeOffset.UtcNow);
            Assert.IsNotNull(snapshot.ScheduledStop);
            Assert.IsNotNull(snapshot.LastJournalWrite);
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    private static async Task AssertSocketFailureAsync(Task capture)
    {
        var error = await Assert.ThrowsAsync<Exception>(() => capture.WaitAsync(Deadline));
        Assert.IsTrue(error is SocketException or ObjectDisposedException or OperationCanceledException, error.ToString());
    }

    private static async Task SendAtAsync(UdpClient sender, IPEndPoint target, ReceiptClock clock, int seconds, byte[] packet)
    {
        clock.Set(seconds);
        await sender.SendAsync(packet, target).AsTask().WaitAsync(Deadline);
        Assert.AreEqual(Start.AddSeconds(seconds), await clock.NextReadAsync());
    }

    private static byte[] HeartbeatPacket(string id) => MessagePacket(new Heartbeat(id, "3.0.2-fixture", ""));

    private static byte[] MessagePacket<T>(T message) where T : WsjtxMessage, IWsjtxDirectionIn
    {
        var data = new byte[128];
        var size = message.WriteMessageTo(data);
        return data[..size];
    }

    private static byte[] StatusPacket(string id, ulong dialHz)
    {
        var data = new byte[256];
        var writer = WriteHeader(data, MessageType.Status, id);
        writer.WriteUInt64(dialHz);
        writer.WriteString("FT8");
        writer.WriteString(""); // DX call
        writer.WriteString(""); // Report
        writer.WriteString("FT8");
        writer.WriteBool(false); // Tx enabled
        writer.WriteBool(false); // Transmitting
        writer.WriteBool(false); // Decoding
        writer.WriteUInt32(1500); // Rx DF
        writer.WriteUInt32(1500); // Tx DF
        writer.WriteString(""); // DE call
        writer.WriteString(""); // DE grid
        writer.WriteString(""); // DX grid
        writer.WriteBool(false); // Tx watchdog
        writer.WriteString(""); // Submode
        writer.WriteBool(false); // Fast mode
        return data[..writer.Position];
    }

    private static byte[] DecodePacket(string id, int snr)
    {
        var data = new byte[256];
        var writer = WriteHeader(data, MessageType.Decode, id);
        writer.WriteBool(true);
        writer.WriteUInt32((uint)Start.AddSeconds(15).TimeOfDay.TotalMilliseconds);
        writer.WriteInt32(snr);
        writer.WriteDouble(0.25);
        writer.WriteUInt32(1200);
        writer.WriteString("~");
        writer.WriteString("CQ K1ABC FN42");
        writer.WriteBool(false); // Low confidence
        writer.WriteBool(false); // Off air
        return data[..writer.Position];
    }

    private static WsjtxMessageWriter WriteHeader(byte[] data, MessageType type, string id)
    {
        var writer = new WsjtxMessageWriter(data);
        writer.WriteUInt32(0xadbccbda);
        writer.WriteUInt32(3);
        writer.WriteEnum(type);
        writer.WriteString(id);
        return writer;
    }

    private sealed class ReceiptClock : TimeProvider
    {
        private readonly Channel<DateTimeOffset> _reads = Channel.CreateUnbounded<DateTimeOffset>();
        private long _seconds;

        public void Set(int seconds) => Interlocked.Exchange(ref _seconds, seconds);

        public Task<DateTimeOffset> NextReadAsync() => _reads.Reader.ReadAsync().AsTask().WaitAsync(Deadline);

        public override DateTimeOffset GetUtcNow()
        {
            var at = Start.AddSeconds(Interlocked.Read(ref _seconds));
            _reads.Writer.TryWrite(at);
            return at;
        }
    }
}
