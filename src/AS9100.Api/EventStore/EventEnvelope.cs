using System.Text.Json;

namespace AS9100.Api.EventStore;

/// <summary>
/// An event that has been persisted. Envelope fields per spec §6.
/// <paramref name="Payload"/> is the raw JSON element; slices read the fields they care about.
/// The <c>blob</c> column is deliberately NOT carried here — attachment bytes are streamed
/// straight from the event database on download and never held in the in-memory read model.
/// </summary>
public sealed record EventEnvelope(
    long EventSequence,
    Guid EventId,
    Guid StreamId,
    int StreamVersion,
    string EventType,
    DateTimeOffset OccurredUtc,
    string UserId,
    JsonElement Payload,
    bool HasBlob);

/// <summary>An event a command has decided to emit, not yet persisted.</summary>
public sealed record PendingEvent(string EventType, object Payload, byte[]? Blob = null)
{
    /// <summary>Assigned by the store at append time so the emitting command can reference it.</summary>
    public Guid EventId { get; } = Guid.NewGuid();
}
