using System.Diagnostics;
using AS9100.Api.Domain;
using AS9100.Api.EventStore;

namespace AS9100.Api.ReadModel;

/// <summary>Raised when a caller's <c>minEventSequence</c> was not reached inside the wait budget.</summary>
public sealed class ReadModelTimeoutException(string message) : Exception(message);

/// <summary>
/// The in-memory read model (spec §2.3, §9). Not persisted — incrementally projected from the
/// write-model event feed at time of invocation, and rebuilt from scratch on restart.
///
/// One shared catch-up store backs all four queries: they are pure functions over the same
/// projected state, which keeps the projection logic (and its <c>minEventSequence</c> handling) in
/// a single place. It holds metadata only; attachment bytes are never loaded here.
/// </summary>
public sealed class ReadModelStore(SqliteEventStore store)
{
    private const int BatchSize = 500;
    private static readonly TimeSpan WaitBudget = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(25);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<Guid, ControlledItemState> _items = [];
    private long _cursor;

    /// <summary>Global sequence of the most recent event applied to the projection.</summary>
    public long AppliedSequence => Interlocked.Read(ref _cursor);

    /// <summary>
    /// Catches the projection up, then runs <paramref name="project"/> over it.
    ///
    /// When <paramref name="minEventSequence"/> is supplied, the query does not return until that
    /// sequence has been applied (spec §2.3 step 3) — this is the read-your-write contract of
    /// spec §9.1. The wait is bounded: an unreachable sequence would otherwise pin a request
    /// thread forever, so we give up after <see cref="WaitBudget"/> and surface 504. On the normal
    /// path there is no waiting at all, because the command's transaction committed before it
    /// returned the sequence to the caller.
    /// </summary>
    public async Task<T> ProjectAsync<T>(
        long? minEventSequence,
        Func<IReadOnlyDictionary<Guid, ControlledItemState>, T> project,
        CancellationToken ct = default)
    {
        var started = Stopwatch.StartNew();

        while (true)
        {
            await _gate.WaitAsync(ct);
            try
            {
                await ApplyPendingEventsAsync(ct);

                if (minEventSequence is not { } required || _cursor >= required)
                    return project(_items);
            }
            finally
            {
                _gate.Release();
            }

            if (started.Elapsed > WaitBudget)
            {
                throw new ReadModelTimeoutException(
                    $"Timed out waiting for event sequence {minEventSequence} to be applied; the read model is at {AppliedSequence}.");
            }

            await Task.Delay(PollInterval, ct);
        }
    }

    /// <summary>Runs a query and maps a blown wait budget to 504 (see <see cref="ProjectAsync{T}"/>).</summary>
    public async Task<IResult> QueryAsync<T>(
        long? minEventSequence,
        Func<IReadOnlyDictionary<Guid, ControlledItemState>, T> project,
        CancellationToken ct = default)
    {
        try
        {
            return Results.Ok(await ProjectAsync(minEventSequence, project, ct));
        }
        catch (ReadModelTimeoutException exception)
        {
            return Results.Problem(
                title: "ReadModelTimeout",
                detail: exception.Message,
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
    }

    /// <summary>
    /// Drains the global feed into the projection. Safe to page with a plain "&gt; cursor" because
    /// appends are serialised — the store holds its append lock for the whole append.
    /// </summary>
    private async Task ApplyPendingEventsAsync(CancellationToken ct)
    {
        while (true)
        {
            var batch = await store.ReadFromSequenceAsync(_cursor, BatchSize, ct);
            if (batch.Count == 0)
                return;

            foreach (var envelope in batch)
            {
                var current = _items.TryGetValue(envelope.StreamId, out var existing) ? existing : ControlledItemState.Empty;
                _items[envelope.StreamId] = ControlledItemState.Evolve(current, envelope);
            }

            Interlocked.Exchange(ref _cursor, batch[^1].EventSequence);

            if (batch.Count < BatchSize)
                return;
        }
    }
}
