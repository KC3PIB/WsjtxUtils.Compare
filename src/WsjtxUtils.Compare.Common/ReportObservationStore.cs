using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace WsjtxUtils.Compare.Common;

// A report can encounter late decodes. Ordering by slot on disk preserves those decodes
// without keeping the session's observations live in the managed heap.
internal sealed class ReportObservationStore : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SqliteTransaction _transaction;
    private readonly SqliteCommand _insert;
    private readonly SqliteParameter _slot;
    private readonly SqliteParameter _sequence;
    private readonly SqliteParameter _payload;
    private long _nextSequence;
    private readonly ArrayBufferWriter<byte> _buffer = new(512);
    private readonly Utf8JsonWriter _json;
    private readonly DirectoryInfo _directory;

    public static ReportObservationStore Create()
    {
        var directory = Directory.CreateTempSubdirectory("compare-report-");
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory.FullName, "observations.sqlite"),
            Pooling = false
        }.ToString());
        try
        {
            return new ReportObservationStore(directory, connection);
        }
        catch
        {
            connection.Dispose();
            directory.Delete(recursive: true);
            throw;
        }
    }

    private ReportObservationStore(DirectoryInfo directory, SqliteConnection connection)
    {
        _directory = directory;
        _connection = connection;
        connection.Open();
        using var setup = connection.CreateCommand();
        // The scratch database is rebuilt from the journal.
        setup.CommandText = """
            PRAGMA synchronous = OFF;
            PRAGMA cache_size = -2048;
            CREATE TABLE observations (
                slot INTEGER NOT NULL,
                sequence INTEGER NOT NULL,
                payload BLOB NOT NULL,
                PRIMARY KEY (slot, sequence)
            ) WITHOUT ROWID;
            """;
        setup.ExecuteNonQuery();
        _transaction = connection.BeginTransaction();
        _insert = connection.CreateCommand();
        _insert.Transaction = _transaction;
        _insert.CommandText = "INSERT INTO observations VALUES ($slot, $sequence, $payload)";
        _slot = _insert.Parameters.Add("$slot", SqliteType.Integer);
        _sequence = _insert.Parameters.Add("$sequence", SqliteType.Integer);
        _payload = _insert.Parameters.Add("$payload", SqliteType.Blob);
        _json = new Utf8JsonWriter(_buffer);
    }

    public void Add(Observation observation)
    {
        _buffer.ResetWrittenCount();
        _json.Reset();
        JsonSerializer.Serialize(_json, observation, ObservationStorageJson.Default.Observation);
        _json.Flush();
        _slot.Value = observation.Slot.UtcTicks;
        _sequence.Value = _nextSequence++;
        _payload.Value = _buffer.WrittenSpan.ToArray();
        _insert.ExecuteNonQuery();
    }

    public IEnumerable<Observation> Read(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _transaction.Commit();
        using var query = _connection.CreateCommand();
        query.CommandText = "SELECT payload FROM observations ORDER BY slot, sequence";
        using var reader = query.ExecuteReader();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return JsonSerializer.Deserialize(reader.GetFieldValue<byte[]>(0),
                ObservationStorageJson.Default.Observation)
                ?? throw new InvalidDataException("Missing observation in the report database.");
        }
    }

    public void Dispose()
    {
        try
        {
            _json.Dispose();
            _insert.Dispose();
            _transaction.Dispose();
        }
        finally
        {
            _connection.Dispose();
            _directory.Delete(recursive: true);
        }
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    IgnoreReadOnlyProperties = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(Observation))]
internal sealed partial class ObservationStorageJson : JsonSerializerContext;
