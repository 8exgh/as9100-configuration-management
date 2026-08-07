using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AS9100.Api.EventStore;

/// <summary>Raised when the stream moved under us; the caller maps it to 409 (spec §7.2).</summary>
public sealed class ConcurrencyException(string message) : Exception(message);

/// <summary>
/// Cross-stream reads available to a command <em>while the append lock is held</em>. Used only by
/// <c>RegisterControlledItem</c> to derive the next per-type controlled ID (spec §4) without any
/// chance of two registrations picking the same number.
/// </summary>
public interface IAppendContext
{
    Task<int> CountEventsWithPayloadValueAsync(string eventType, string jsonKey, string value, CancellationToken ct);
}

/// <summary>
/// The only class that talks to a tenant's event database. Single append-only table (spec §2.5),
/// one SQLite file per tenant — a tenant's entire audit trail is one portable file.
/// </summary>
public sealed class SqliteEventStore
{
    /// <summary>
    /// Serialises appends for this tenant, playing the role a database-level advisory lock would:
    /// <c>event_sequence</c> comes from AUTOINCREMENT, which assigns at INSERT but only becomes
    /// visible at COMMIT. Two interleaved appends could commit out of sequence order, and a reader
    /// polling "where event_sequence &gt; cursor" would skip the earlier one permanently. Holding
    /// this semaphore for the whole append makes sequence-assignment order equal commit order, so
    /// "&gt; cursor" polling is gap-free. The API is the sole writer process, so an in-process
    /// lock is sufficient.
    /// </summary>
    private readonly SemaphoreSlim _appendLock = new(1, 1);

    private readonly string _connectionString;

    public SqliteEventStore(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Pooling = true,
            DefaultTimeout = 10,
        }.ToString();
    }

    public static readonly JsonSerializerOptions PayloadJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    private const string SelectColumns =
        "event_sequence, event_id, stream_id, stream_version, event_type, occurred_utc, user_id, payload, (blob is not null) as has_blob";

    /// <summary>Applies the (idempotent) write-model schema and turns on WAL so reads never block appends.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "pragma journal_mode=wal;" + ReadSchemaSql();
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Loads every event for one aggregate since the beginning of time (spec §2.2 step 2).
    /// </summary>
    public async Task<IReadOnlyList<EventEnvelope>> ReadStreamAsync(Guid streamId, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"select {SelectColumns} from events where stream_id = @streamId order by stream_version";
        command.Parameters.AddWithValue("@streamId", streamId.ToString());

        return await ReadEnvelopesAsync(command, ct);
    }

    /// <summary>
    /// The global feed the in-memory read model catches up from (spec §2.3). Safe to poll with a
    /// simple "&gt; cursor" because appends are serialised — see <see cref="_appendLock"/>.
    /// </summary>
    public async Task<IReadOnlyList<EventEnvelope>> ReadFromSequenceAsync(long afterSequence, int batchSize, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"select {SelectColumns} from events where event_sequence > @after order by event_sequence limit @batchSize";
        command.Parameters.AddWithValue("@after", afterSequence);
        command.Parameters.AddWithValue("@batchSize", batchSize);

        return await ReadEnvelopesAsync(command, ct);
    }

    /// <summary>
    /// Streams attachment bytes straight from the write model. Blobs are never held in the
    /// read model, so this is the only path that materialises them (spec §6.3).
    /// </summary>
    public async Task<byte[]?> ReadBlobAsync(Guid eventId, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "select blob from events where event_id = @eventId";
        command.Parameters.AddWithValue("@eventId", eventId.ToString());

        var result = await command.ExecuteScalarAsync(ct);
        return result as byte[];
    }

    /// <summary>
    /// Appends the events produced by <paramref name="produceEvents"/> atomically at
    /// <paramref name="expectedVersion"/> + 1.., and returns the global sequence of the last one
    /// (spec §2.2 steps 5-6).
    ///
    /// <paramref name="produceEvents"/> runs <em>inside</em> the transaction, after the append
    /// lock is taken, so a command that needs a cross-stream read (controlled-ID generation) sees
    /// a stable world.
    /// </summary>
    /// <exception cref="ConcurrencyException">The stream is not at <paramref name="expectedVersion"/>.</exception>
    public async Task<long> AppendAsync(
        Guid streamId,
        int expectedVersion,
        string userId,
        Func<IAppendContext, CancellationToken, Task<IReadOnlyList<PendingEvent>>> produceEvents,
        CancellationToken ct = default)
    {
        await _appendLock.WaitAsync(ct);
        try
        {
            await using var connection = await OpenAsync(ct);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);

            // Optimistic concurrency (spec §7.2): re-check the stream head now that writes are serialised.
            int currentVersion;
            await using (var versionCommand = connection.CreateCommand())
            {
                versionCommand.Transaction = transaction;
                versionCommand.CommandText = "select coalesce(max(stream_version), 0) from events where stream_id = @streamId";
                versionCommand.Parameters.AddWithValue("@streamId", streamId.ToString());
                currentVersion = Convert.ToInt32(await versionCommand.ExecuteScalarAsync(ct));
            }

            if (currentVersion != expectedVersion)
            {
                throw new ConcurrencyException(
                    $"Stream {streamId} is at version {currentVersion}, expected {expectedVersion}. Reload and retry.");
            }

            var events = await produceEvents(new AppendContext(connection, transaction), ct);
            if (events.Count == 0)
                throw new InvalidOperationException("A command must append at least one event.");

            var occurredUtc = DateTimeOffset.UtcNow;
            long lastSequence = 0;
            var version = expectedVersion;

            foreach (var pending in events)
            {
                version++;

                await using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText =
                    """
                    insert into events (event_id, stream_id, stream_version, event_type, occurred_utc, user_id, payload, blob)
                    values (@eventId, @streamId, @streamVersion, @eventType, @occurredUtc, @userId, @payload, @blob)
                    returning event_sequence
                    """;

                insert.Parameters.AddWithValue("@eventId", pending.EventId.ToString());
                insert.Parameters.AddWithValue("@streamId", streamId.ToString());
                insert.Parameters.AddWithValue("@streamVersion", version);
                insert.Parameters.AddWithValue("@eventType", pending.EventType);
                insert.Parameters.AddWithValue("@occurredUtc", occurredUtc.ToString("O"));
                insert.Parameters.AddWithValue("@userId", userId);
                insert.Parameters.AddWithValue("@payload",
                    JsonSerializer.Serialize(pending.Payload, pending.Payload.GetType(), PayloadJsonOptions));
                insert.Parameters.AddWithValue("@blob", (object?)pending.Blob ?? DBNull.Value);

                lastSequence = Convert.ToInt64(await insert.ExecuteScalarAsync(ct));
            }

            await transaction.CommitAsync(ct);
            return lastSequence;
        }
        finally
        {
            _appendLock.Release();
        }
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct);
        return connection;
    }

    private static async Task<IReadOnlyList<EventEnvelope>> ReadEnvelopesAsync(SqliteCommand command, CancellationToken ct)
    {
        var results = new List<EventEnvelope>();

        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            using var document = JsonDocument.Parse(reader.GetString(7));
            results.Add(new EventEnvelope(
                EventSequence: reader.GetInt64(0),
                EventId: Guid.Parse(reader.GetString(1)),
                StreamId: Guid.Parse(reader.GetString(2)),
                StreamVersion: reader.GetInt32(3),
                EventType: reader.GetString(4),
                OccurredUtc: DateTimeOffset.Parse(reader.GetString(5), null, System.Globalization.DateTimeStyles.RoundtripKind),
                UserId: reader.GetString(6),
                Payload: document.RootElement.Clone(),
                HasBlob: reader.GetBoolean(8)));
        }

        return results;
    }

    private static string ReadSchemaSql()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = assembly.GetManifestResourceNames().Single(name => name.EndsWith("Schema.sql", StringComparison.Ordinal));

        using var stream = assembly.GetManifestResourceStream(resourceName)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private sealed class AppendContext(SqliteConnection connection, SqliteTransaction transaction) : IAppendContext
    {
        public async Task<int> CountEventsWithPayloadValueAsync(string eventType, string jsonKey, string value, CancellationToken ct)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                "select count(*) from events where event_type = @eventType and json_extract(payload, '$.' || @jsonKey) = @value";
            command.Parameters.AddWithValue("@eventType", eventType);
            command.Parameters.AddWithValue("@jsonKey", jsonKey);
            command.Parameters.AddWithValue("@value", value);

            return Convert.ToInt32(await command.ExecuteScalarAsync(ct));
        }
    }
}
