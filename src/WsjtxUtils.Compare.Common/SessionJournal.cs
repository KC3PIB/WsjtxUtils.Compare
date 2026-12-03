using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;
using WsjtxUtils.Compare.Common.Settings;
using WsjtxUtils.WsjtxMessages.Messages;

namespace WsjtxUtils.Compare.Common;

internal sealed record SessionHeader(int Version, DateTimeOffset StartedAt, CompareSettings Settings);

internal sealed record SessionEvent(DateTimeOffset At, string Id = "", string Endpoint = "",
    Heartbeat? Heartbeat = null, Status? Status = null, Decode? Decode = null, WSPRDecode? Wspr = null,
    bool Closed = false, bool ConflictingEndpoint = false, bool Ended = false, CaptureTransportStats? Transport = null);

internal sealed class SessionJournal : IAsyncDisposable
{
    public const string FileName = "observations.jsonl";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        IgnoreReadOnlyProperties = true
    };

    private readonly FileStream _stream;
    private readonly ArrayBufferWriter<byte> _buffer = new(1024);
    private readonly Utf8JsonWriter _writer;

    private SessionJournal(string path)
    {
        // Complete each record's write to the OS before accepting the next journal entry.
        _stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
            bufferSize: 1, FileOptions.Asynchronous);
        _writer = new Utf8JsonWriter(_buffer);
    }

    public static async ValueTask<SessionHeader> ReadHeaderAsync(TextReader reader, CancellationToken cancellationToken)
    {
        var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<SessionHeader>(line ?? "", Json) is { Version: 1, Settings: not null } header
            ? header
            : throw new InvalidDataException("Unsupported or missing session header.");
    }

    public static async ValueTask<SessionJournal> CreateAsync(string path, SessionHeader header)
    {
        var journal = new SessionJournal(path);
        try
        {
            await journal.AppendAsync(header).ConfigureAwait(false);
            return journal;
        }
        catch
        {
            await journal.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public ValueTask WriteAsync(SessionEvent entry) => AppendAsync(entry);

    private ValueTask AppendAsync<T>(T entry)
    {
        _buffer.ResetWrittenCount();
        _writer.Reset();
        JsonSerializer.Serialize(_writer, entry, Json);
        _writer.Flush();
        _buffer.Write("\n"u8);

        return _stream.WriteAsync(_buffer.WrittenMemory);
    }

    public ValueTask DisposeAsync()
    {
        _writer.Dispose();
        return _stream.DisposeAsync();
    }
}
