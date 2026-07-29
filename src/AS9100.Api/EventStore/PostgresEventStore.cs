using System.Data;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace AS9100.Api.EventStore;

/// <summary>Raised when the stream moved under us; the caller maps it to 409 (spec §7.2).</summary>
public sealed class ConcurrencyException(string message) : Exception(message);

/// <summary>
/// Cross-stream reads available to a command <em>while the append transaction holds the global
/// append lock</em>. Used only by <c>RegisterControlledItem</c> to derive the next per-type
/// controlled ID (spec §4) without any chance of two registrations picking the same number.
/// </summary>
public interface IAppendContext
{
    Task<int> CountEventsWithPayloadValueAsync(string eventType, string jsonKey, string value, CancellationToken ct);
}

/// <summary>
/// The only class that talks to Postgres. Single append-only table (spec §2.5).
/// </summary>
public sealed class PostgresEventStore(NpgsqlDataSource dataSource)
{
    /// <summary>
    /// Arbitrary constant identifying the single global append lock.
    ///
    /// Why this exists: <c>event_sequence</c> comes from a bigserial, which assigns at INSERT but
    /// only becomes visible at COMMIT. Two concurrent appends can take sequences 5 and 6 while 6
    /// commits first — a reader polling "where event_sequence > cursor" would advance past 5 and
    /// lose it permanently, silently breaking the read model, the read-your-write contract
    /// (spec §9.1) and the background processor. Taking a transaction-scoped advisory lock for the
    /// whole append serialises writes, so sequence-assignment order equals commit order and
    /// "> cursor" polling is gap-free. This trades write throughput for correctness, which is the
    /// right call at MVP scale; the scalable alternative is gap-tolerant low-watermark polling.
    /// </summary>
    private const long GlobalAppendLockKey = 8675309L;

    public static readonly JsonSerializerOptions PayloadJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    private const string SelectColumns =
        "event_sequence, event_id, stream_id, stream_version, event_type, occurred_utc, user_id, payload, (blob is not null) as has_blob";

    /// <summary>
    /// Loads every event for one aggregate since the beginning of time (spec §2.2 step 2).
    /// </summary>
    public async Task<IReadOnlyList<EventEnvelope>> ReadStreamAsync(Guid streamId, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand(
            $"select {SelectColumns} from events where stream_id = @streamId order by stream_version");
        command.Parameters.AddWithValue("streamId", streamId);

        return await ReadEnvelopesAsync(command, ct);
    }

    /// <summary>
    /// The global feed the in-memory read model catches up from (spec §2.3). Safe to poll with a
    /// simple "&gt; cursor" because appends are serialised — see <see cref="GlobalAppendLockKey"/>.
    /// </summary>
    public async Task<IReadOnlyList<EventEnvelope>> ReadFromSequenceAsync(long afterSequence, int batchSize, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand(
            $"select {SelectColumns} from events where event_sequence > @after order by event_sequence limit @batchSize");
        command.Parameters.AddWithValue("after", afterSequence);
        command.Parameters.AddWithValue("batchSize", batchSize);

        return await ReadEnvelopesAsync(command, ct);
    }

    /// <summary>
    /// Streams attachment bytes straight from the write model. Blobs are never held in the
    /// read model, so this is the only path that materialises them (spec §6.3).
    /// </summary>
    public async Task<byte[]?> ReadBlobAsync(Guid eventId, CancellationToken ct = default)
    {
        await using var command = dataSource.CreateCommand("select blob from events where event_id = @eventId");
        command.Parameters.AddWithValue("eventId", eventId);

        var result = await command.ExecuteScalarAsync(ct);
        return result as byte[];
    }

    /// <summary>
    /// Appends the events produced by <paramref name="produceEvents"/> atomically at
    /// <paramref name="expectedVersion"/> + 1.., and returns the global sequence of the last one
    /// (spec §2.2 steps 5-6).
    ///
    /// <paramref name="produceEvents"/> runs <em>inside</em> the transaction, after the global
    /// append lock is taken, so a command that needs a cross-stream read (controlled-ID
    /// generation) sees a stable world.
    /// </summary>
    /// <exception cref="ConcurrencyException">The stream is not at <paramref name="expectedVersion"/>.</exception>
    public async Task<long> AppendAsync(
        Guid streamId,
        int expectedVersion,
        string userId,
        Func<IAppendContext, CancellationToken, Task<IReadOnlyList<PendingEvent>>> produceEvents,
        CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        await using (var lockCommand = new NpgsqlCommand("select pg_advisory_xact_lock(@key)", connection, transaction))
        {
            lockCommand.Parameters.AddWithValue("key", GlobalAppendLockKey);
            await lockCommand.ExecuteNonQueryAsync(ct);
        }

        // Optimistic concurrency (spec §7.2): re-check the stream head now that writes are serialised.
        int currentVersion;
        await using (var versionCommand = new NpgsqlCommand(
            "select coalesce(max(stream_version), 0) from events where stream_id = @streamId", connection, transaction))
        {
            versionCommand.Parameters.AddWithValue("streamId", streamId);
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

            await using var insert = new NpgsqlCommand(
                """
                insert into events (event_id, stream_id, stream_version, event_type, occurred_utc, user_id, payload, blob)
                values (@eventId, @streamId, @streamVersion, @eventType, @occurredUtc, @userId, @payload, @blob)
                returning event_sequence
                """, connection, transaction);

            insert.Parameters.AddWithValue("eventId", pending.EventId);
            insert.Parameters.AddWithValue("streamId", streamId);
            insert.Parameters.AddWithValue("streamVersion", version);
            insert.Parameters.AddWithValue("eventType", pending.EventType);
            insert.Parameters.AddWithValue("occurredUtc", occurredUtc);
            insert.Parameters.AddWithValue("userId", userId);
            insert.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(pending.Payload, pending.Payload.GetType(), PayloadJsonOptions),
            });
            insert.Parameters.Add(new NpgsqlParameter("blob", NpgsqlDbType.Bytea)
            {
                Value = (object?)pending.Blob ?? DBNull.Value,
            });

            lastSequence = Convert.ToInt64(await insert.ExecuteScalarAsync(ct));
        }

        await transaction.CommitAsync(ct);
        return lastSequence;
    }

    private static async Task<IReadOnlyList<EventEnvelope>> ReadEnvelopesAsync(NpgsqlCommand command, CancellationToken ct)
    {
        var results = new List<EventEnvelope>();

        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            using var document = JsonDocument.Parse(reader.GetString(7));
            results.Add(new EventEnvelope(
                EventSequence: reader.GetInt64(0),
                EventId: reader.GetGuid(1),
                StreamId: reader.GetGuid(2),
                StreamVersion: reader.GetInt32(3),
                EventType: reader.GetString(4),
                OccurredUtc: reader.GetFieldValue<DateTimeOffset>(5),
                UserId: reader.GetString(6),
                Payload: document.RootElement.Clone(),
                HasBlob: reader.GetBoolean(8)));
        }

        return results;
    }

    private sealed class AppendContext(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAppendContext
    {
        public async Task<int> CountEventsWithPayloadValueAsync(string eventType, string jsonKey, string value, CancellationToken ct)
        {
            await using var command = new NpgsqlCommand(
                "select count(*) from events where event_type = @eventType and payload ->> @jsonKey = @value",
                connection, transaction);
            command.Parameters.AddWithValue("eventType", eventType);
            command.Parameters.AddWithValue("jsonKey", jsonKey);
            command.Parameters.AddWithValue("value", value);

            return Convert.ToInt32(await command.ExecuteScalarAsync(ct));
        }
    }
}
