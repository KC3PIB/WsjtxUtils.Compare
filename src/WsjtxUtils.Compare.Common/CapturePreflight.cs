using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using WsjtxUtils.Compare.Common.Settings;

namespace WsjtxUtils.Compare.Common;

internal static class CapturePreflight
{
    private static readonly byte[] ProbeContents = [0];

    public static async Task<Socket> OpenAsync(CompareSettings settings, ILogger logger, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var endpoint = new IPEndPoint(IPAddress.Parse(settings.Server.Address), settings.Server.Port);
        Socket socket;
        try
        {
            socket = CaptureListener.Bind(endpoint.Address, endpoint.Port, logger);
        }
        catch (SocketException ex)
        {
            var guidance = ex.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? "Stop the other listener or choose a different UDP port."
                : "Check the listener address, port, and local network settings.";
            throw new IOException($"Could not open UDP listener {endpoint}. {guidance} {ex.Message}", ex);
        }

        try
        {
            Directory.CreateDirectory(settings.OutputDirectory);
            var probe = Path.Combine(settings.OutputDirectory, $".wsjtx-compare-{Guid.NewGuid():N}.tmp");
            await using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            await stream.WriteAsync(ProbeContents, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            return socket;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            socket.Dispose();
            throw new IOException($"Cannot write to the output folder '{settings.OutputDirectory}'. Choose a writable folder. {ex.Message}", ex);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
