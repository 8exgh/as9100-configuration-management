using System.Text.Json;
using AS9100.Api.Domain;
using AS9100.Api.EventStore;

namespace AS9100.Tests.Aggregate;

/// <summary>
/// Builds the "given" half of a Given/When/Then spec: a stream of events for one controlled item,
/// folded into aggregate state via the same <see cref="ControlledItemState.Evolve"/> the production
/// command pipeline and read model use. No database involved.
/// </summary>
internal sealed class ItemStream
{
    private readonly List<EventEnvelope> _events = [];
    private int _approvalOrdinal;

    public Guid ControlledItemId { get; } = Guid.NewGuid();

    public ControlledItemState State => ControlledItemState.Rehydrate(_events);

    public static ItemStream Registered(
        ItemType itemType = ItemType.Document,
        string title = "Quality Manual",
        string owner = "alice") =>
        new ItemStream().Append(EventTypes.ControlledItemRegistered, owner,
            static (self, itemType, title, owner) => new Events.ControlledItemRegistered(
                self.ControlledItemId, itemType.ToString(), itemType.FormatControlledId(1), title, owner),
            itemType, title, owner);

    public ItemStream WithRevision(
        Guid revisionId,
        string label = RevisionLabel.First,
        string author = "alice",
        string title = "Quality Manual",
        string changeDescription = "Initial issue.",
        Guid? copiedFrom = null) =>
        Append(EventTypes.RevisionCreated, author, new Events.RevisionCreated(
            revisionId, label, author, title, changeDescription, DateTimeOffset.UtcNow, copiedFrom));

    public ItemStream Submitted(Guid revisionId, string by = "alice") =>
        Append(EventTypes.RevisionSubmittedForReview, by,
            new Events.RevisionSubmittedForReview(revisionId, DateTimeOffset.UtcNow));

    public ItemStream Approved(Guid revisionId, string by = "bob") =>
        Append(EventTypes.RevisionApproved, by,
            new Events.RevisionApproved(revisionId, by, DateTimeOffset.UtcNow, ++_approvalOrdinal));

    public ItemStream Rejected(Guid revisionId, string reason = "Missing tolerances.", string by = "carol") =>
        Append(EventTypes.RevisionRejected, by,
            new Events.RevisionRejected(revisionId, by, reason, DateTimeOffset.UtcNow));

    public ItemStream Obsoleted(Guid revisionId, Guid supersededBy, string by = "system:auto-obsolete") =>
        Append(EventTypes.RevisionObsoleted, by,
            new Events.RevisionObsoleted(revisionId, DateTimeOffset.UtcNow, supersededBy));

    public ItemStream Attached(Guid revisionId, string fileName = "spec.pdf", string by = "alice") =>
        Append(EventTypes.AttachmentAttached, by,
            new Events.AttachmentAttached(revisionId, fileName, "application/pdf", 1024));

    private ItemStream Append(string eventType, string userId, object payload)
    {
        _events.Add(new EventEnvelope(
            EventSequence: _events.Count + 1,
            EventId: Guid.NewGuid(),
            StreamId: ControlledItemId,
            StreamVersion: _events.Count + 1,
            EventType: eventType,
            OccurredUtc: DateTimeOffset.UtcNow,
            UserId: userId,
            // Round-trip through JSON exactly as Postgres would, so the specs exercise the real
            // serialisation contract rather than an in-memory shortcut.
            Payload: JsonSerializer.SerializeToElement(payload, payload.GetType(), PostgresEventStore.PayloadJsonOptions),
            HasBlob: eventType == EventTypes.AttachmentAttached));

        return this;
    }

    private ItemStream Append<T1, T2, T3>(
        string eventType, string userId, Func<ItemStream, T1, T2, T3, object> build, T1 a, T2 b, T3 c) =>
        Append(eventType, userId, build(this, a, b, c));
}
