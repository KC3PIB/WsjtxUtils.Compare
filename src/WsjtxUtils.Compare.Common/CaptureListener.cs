using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using WsjtxUtils.WsjtxMessages;
using WsjtxUtils.WsjtxMessages.Messages;

namespace WsjtxUtils.Compare.Common;

internal static class CaptureListener
{
    private const int DatagramLimit = 1500;
    private const int ReceiveBufferSize = 1024 * 1024;
    private const int QueueCapacity = 2048;

    public static Socket Bind(IPAddress address, int port, ILogger logger)
    {
        var isIPv4 = address.AddressFamily == AddressFamily.InterNetwork;
        var multicast = isIPv4 ? address.GetAddressBytes()[0] is >= 224 and <= 239 : address.IsIPv6Multicast;
        var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (!isIPv4 && !multicast)
                socket.DualMode = true;
            socket.ExclusiveAddressUse = !multicast;
            if (multicast)
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            if (socket.ReceiveBufferSize < ReceiveBufferSize)
            {
                try
                {
                    socket.ReceiveBufferSize = ReceiveBufferSize;
                }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.NoBufferSpaceAvailable
                    or SocketError.InvalidArgument or SocketError.ProtocolOption or SocketError.OperationNotSupported
                    or SocketError.AccessDenied)
                {
                    logger.LogWarning(ex, "The OS rejected the requested UDP receive buffer. Using {BufferSize} bytes.",
                        socket.ReceiveBufferSize);
                }
            }

            var bindAddress = multicast ? (isIPv4 ? IPAddress.Any : IPAddress.IPv6Any) : address;
            socket.Bind(new IPEndPoint(bindAddress, port));
            if (multicast && isIPv4)
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(address));
            else if (multicast)
                socket.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.AddMembership,
                    new IPv6MulticastOption(address, address.ScopeId));
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static async Task RunAsync(Socket socket, Func<SessionEvent, ValueTask> recordAsync,
        TimeProvider clock, DateTimeOffset startedAt, ILogger logger, CancellationToken cancellationToken,
        int queueCapacity = QueueCapacity, CaptureDiagnostics? diagnostics = null)
    {
        var queue = Channel.CreateBounded<SessionEvent>(new BoundedChannelOptions(queueCapacity)
        {
            SingleReader = true,
            SingleWriter = true
        });
        using var writerFailed = new CancellationTokenSource();
        using var stopReceiving = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, writerFailed.Token);

        // A receive failure closes the queue but lets the writer drain before we surface the error.
        // A journal failure cancels both socket reads and pending enqueues because the writer cannot drain.
        var producer = ReceiveAsync(socket, queue.Writer, clock, startedAt, logger, stopReceiving.Token, writerFailed.Token, diagnostics);
        var consumer = ConsumeAsync();
        await Task.WhenAll(producer, consumer).ConfigureAwait(false);

        async Task ConsumeAsync()
        {
            try
            {
                await foreach (var entry in queue.Reader.ReadAllAsync().ConfigureAwait(false))
                    await recordAsync(entry).ConfigureAwait(false);
            }
            catch
            {
                await writerFailed.CancelAsync().ConfigureAwait(false);
                throw;
            }
        }
    }

    private static async Task ReceiveAsync(Socket socket, ChannelWriter<SessionEvent> queue, TimeProvider clock,
        DateTimeOffset lastReceipt, ILogger logger, CancellationToken stopReceiving, CancellationToken writerFailed,
        CaptureDiagnostics? diagnostics)
    {
        try
        {
            var buffer = new byte[DatagramLimit + 1];
            var any = socket.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any;
            EndPoint remote = new IPEndPoint(any, 0);
            while (!stopReceiving.IsCancellationRequested)
            {
                SocketReceiveFromResult packet;
                try
                {
                    packet = await socket.ReceiveFromAsync(buffer.AsMemory(), remote, stopReceiving).ConfigureAwait(false);
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.MessageSize)
                {
                    diagnostics?.Receive();
                    diagnostics?.RejectOversized();
                    continue;
                }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.Interrupted or
                    SocketError.ConnectionReset or SocketError.ConnectionRefused)
                {
                    diagnostics?.RetrySocket();
                    logger.LogWarning(ex, "Retrying UDP receive after socket error {SocketError}.", ex.SocketErrorCode);
                    await Task.Delay(100, stopReceiving).ConfigureAwait(false);
                    continue;
                }

                diagnostics?.Receive();
                if (packet.ReceivedBytes > DatagramLimit)
                {
                    diagnostics?.RejectOversized();
                    continue;
                }

                var receivedAt = clock.GetUtcNow();
                // Preserve journal order if the wall clock moves backward.
                if (receivedAt > lastReceipt)
                    lastReceipt = receivedAt;
                var entry = Decode(buffer.AsMemory(0, packet.ReceivedBytes), lastReceipt, packet.RemoteEndPoint);
                if (entry is not null)
                    await queue.WriteAsync(entry, writerFailed).ConfigureAwait(false);
                else
                    diagnostics?.RejectUnreadableOrUnsupported();
            }
        }
        catch (OperationCanceledException) when (stopReceiving.IsCancellationRequested)
        {
        }
        catch (SocketException ex) when (stopReceiving.IsCancellationRequested &&
            ex.SocketErrorCode is SocketError.OperationAborted or SocketError.Interrupted)
        {
        }
        finally
        {
            queue.TryComplete();
        }
    }

    private static SessionEvent? Decode(Memory<byte> datagram, DateTimeOffset receivedAt, EndPoint endpoint)
    {
        WsjtxMessage? message;
        try
        {
            message = datagram.DeserializeWsjtxMessage();
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException
            or InsufficientMemoryException or OverflowException or NotImplementedException)
        {
            // Bad, truncated and unsupported datagrams must not interrupt capture.
            return null;
        }

        var sender = (IPEndPoint)endpoint;
        var senderAddress = sender.Address.IsIPv4MappedToIPv6 ? sender.Address.MapToIPv4() : sender.Address;
        var senderId = new IPEndPoint(senderAddress, sender.Port).ToString();
        return message switch
        {
            Heartbeat heartbeat => new SessionEvent(receivedAt, heartbeat.Id, senderId, Heartbeat: heartbeat),
            Status status => new SessionEvent(receivedAt, status.Id, senderId, Status: status),
            Decode decode => new SessionEvent(receivedAt, decode.Id, senderId, Decode: decode),
            WSPRDecode wspr => new SessionEvent(receivedAt, wspr.Id, senderId, Wspr: wspr),
            Close close => new SessionEvent(receivedAt, close.Id, senderId, Closed: true),
            _ => null
        };
    }
}
