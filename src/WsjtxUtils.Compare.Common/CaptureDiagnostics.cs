namespace WsjtxUtils.Compare.Common;

internal readonly record struct CaptureTransportStats(long Received, long Accepted, long Oversized, long UnreadableOrUnsupported,
    long UnexpectedReceiver, long EndpointConflicts, long SocketRetries, long JournalFailures)
{
    public long Rejected => Oversized + UnreadableOrUnsupported + UnexpectedReceiver + EndpointConflicts;
}

internal sealed class CaptureDiagnostics
{
    private long _received;
    private long _accepted;
    private long _oversized;
    private long _unreadableOrUnsupported;
    private long _unexpectedReceiver;
    private long _endpointConflicts;
    private long _socketRetries;
    private long _journalFailures;

    public void Receive() => Interlocked.Increment(ref _received);
    public void Accept() => Interlocked.Increment(ref _accepted);
    public void RejectOversized() => Interlocked.Increment(ref _oversized);
    public void RejectUnreadableOrUnsupported() => Interlocked.Increment(ref _unreadableOrUnsupported);
    public void RejectUnexpectedReceiver() => Interlocked.Increment(ref _unexpectedReceiver);
    public void RejectEndpointConflict() => Interlocked.Increment(ref _endpointConflicts);
    public void RetrySocket() => Interlocked.Increment(ref _socketRetries);
    public void FailJournal() => Interlocked.Increment(ref _journalFailures);

    public CaptureTransportStats Snapshot() => new(
        Interlocked.Read(ref _received), Interlocked.Read(ref _accepted),
        Interlocked.Read(ref _oversized), Interlocked.Read(ref _unreadableOrUnsupported),
        Interlocked.Read(ref _unexpectedReceiver), Interlocked.Read(ref _endpointConflicts),
        Interlocked.Read(ref _socketRetries), Interlocked.Read(ref _journalFailures));
}
