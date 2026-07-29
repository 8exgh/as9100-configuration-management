using System.Collections.Immutable;
using AS9100.Api.EventStore;

namespace AS9100.Api.Domain;

/// <summary>A revision entry as rehydrated from the stream (spec §3.4).</summary>
public sealed record RevisionState
{
    public required Guid RevisionId { get; init; }
    public required string RevisionLabel { get; init; }
    public required RevisionStatus Status { get; init; }
    public required string AuthorUserId { get; init; }
    public required string Title { get; init; }
    public required string ChangeDescription { get; init; }
    public required DateTimeOffset CreatedUtc { get; init; }

    public string? ApproverUserId { get; init; }
    public DateTimeOffset? SubmittedUtc { get; init; }
    public DateTimeOffset? ApprovedUtc { get; init; }
    public DateTimeOffset? ObsoletedUtc { get; init; }
    public Guid? SupersededByRevisionId { get; init; }
    public string? RejectionReason { get; init; }

    /// <summary>Set when this revision was created as a copy of another (spec §3.5).</summary>
    public Guid? CopiedFromRevisionId { get; init; }

    /// <summary>Order in which this revision was approved. See <see cref="Events.RevisionApproved"/>.</summary>
    public int? ApprovalOrdinal { get; init; }

    /// <summary>Id of this revision's own <c>AttachmentAttached</c> event, if it has one.</summary>
    public Guid? AttachmentEventId { get; init; }

    public string? AttachmentFileName { get; init; }
    public string? AttachmentContentType { get; init; }
    public int? AttachmentSizeBytes { get; init; }

    public bool IsOpen => Status is RevisionStatus.Draft or RevisionStatus.UnderReview;
}

/// <summary>
/// The <c>ControlledItem</c> aggregate (spec §3.3), rehydrated by folding <see cref="Evolve"/>
/// over the item's entire event stream. One aggregate instance per stream.
/// </summary>
public sealed record ControlledItemState
{
    public static readonly ControlledItemState Empty = new();

    public Guid ControlledItemId { get; init; }
    public ItemType ItemType { get; init; }
    public string ControlledId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string OwnerUserId { get; init; } = string.Empty;
    public ImmutableList<RevisionState> Revisions { get; init; } = [];

    /// <summary>Number of events folded in; the expected version for the next append (spec §7.2).</summary>
    public int StreamVersion { get; init; }

    /// <summary>Ordinal to stamp on the next approval.</summary>
    public int NextApprovalOrdinal { get; init; } = 1;

    public bool Exists => StreamVersion > 0;

    /// <summary>
    /// The single current approved revision (spec §3.3). During the transient window after a
    /// superseding approval and before the background processor obsoletes the prior revision
    /// (spec §8), two revisions are <c>Approved</c>; the one with the highest approval ordinal —
    /// i.e. the most recently approved in event order — wins, so the frontend never sees ambiguity.
    /// </summary>
    public RevisionState? CurrentApprovedRevision =>
        Revisions
            .Where(revision => revision.Status == RevisionStatus.Approved)
            .OrderByDescending(revision => revision.ApprovalOrdinal ?? 0)
            .FirstOrDefault();

    /// <summary>Prior approved revisions still awaiting obsoletion — the background processor's work list.</summary>
    public IEnumerable<RevisionState> SupersededApprovedRevisions
    {
        get
        {
            var current = CurrentApprovedRevision;
            return current is null
                ? []
                : Revisions.Where(revision =>
                    revision.Status == RevisionStatus.Approved && revision.RevisionId != current.RevisionId);
        }
    }

    /// <summary>The one in-flight <c>Draft</c>/<c>UnderReview</c> revision, if any. Backs the CreateRevision 409.</summary>
    public RevisionState? OpenRevision => Revisions.FirstOrDefault(revision => revision.IsOpen);

    public RevisionState? FindRevision(Guid revisionId) =>
        Revisions.FirstOrDefault(revision => revision.RevisionId == revisionId);

    public RevisionState? LatestRevision => Revisions.Count == 0 ? null : Revisions[^1];

    /// <summary>
    /// The event holding the bytes a revision should serve. A revision created as a copy inherits
    /// its source's attachment (spec §3.5) until it attaches its own, so this walks the copy chain.
    /// </summary>
    public (Guid EventId, string FileName, string ContentType)? ResolveAttachment(Guid revisionId)
    {
        var visited = new HashSet<Guid>();
        var revision = FindRevision(revisionId);

        while (revision is not null && visited.Add(revision.RevisionId))
        {
            if (revision.AttachmentEventId is { } eventId)
                return (eventId, revision.AttachmentFileName!, revision.AttachmentContentType!);

            revision = revision.CopiedFromRevisionId is { } source ? FindRevision(source) : null;
        }

        return null;
    }

    public bool HasAttachment(Guid revisionId) => ResolveAttachment(revisionId) is not null;

    public static ControlledItemState Rehydrate(IEnumerable<EventEnvelope> events) =>
        events.Aggregate(Empty, Evolve);

    /// <summary>
    /// The single fold used by command validation, the read model and the tests. Keeping one
    /// implementation is what guarantees the write and read sides can never disagree.
    /// </summary>
    public static ControlledItemState Evolve(ControlledItemState state, EventEnvelope envelope)
    {
        var payload = envelope.Payload;
        var next = state with { StreamVersion = envelope.StreamVersion };

        switch (envelope.EventType)
        {
            case EventTypes.ControlledItemRegistered:
                return next with
                {
                    ControlledItemId = payload.GetGuid("controlledItemId"),
                    ItemType = Enum.Parse<ItemType>(payload.GetString("itemType")),
                    ControlledId = payload.GetString("controlledId"),
                    Title = payload.GetString("title"),
                    OwnerUserId = payload.GetString("ownerUserId"),
                };

            case EventTypes.RevisionCreated:
                return next with
                {
                    Revisions = next.Revisions.Add(new RevisionState
                    {
                        RevisionId = payload.GetGuid("revisionId"),
                        RevisionLabel = payload.GetString("revisionLabel"),
                        Status = RevisionStatus.Draft,
                        AuthorUserId = payload.GetString("authorUserId"),
                        Title = payload.GetString("title"),
                        ChangeDescription = payload.GetStringOrNull("changeDescription") ?? string.Empty,
                        CreatedUtc = payload.GetDateTimeOffset("createdUtc"),
                        CopiedFromRevisionId = payload.GetGuidOrNull("copiedFromRevisionId"),
                    }),
                };

            case EventTypes.RevisionSubmittedForReview:
                return next.MapRevision(payload.GetGuid("revisionId"), revision => revision with
                {
                    Status = RevisionStatus.UnderReview,
                    SubmittedUtc = payload.GetDateTimeOffset("submittedUtc"),
                });

            case EventTypes.RevisionApproved:
            {
                var ordinal = payload.TryGet("approvalOrdinal", out var value) ? value.GetInt32() : next.NextApprovalOrdinal;
                return next
                    .MapRevision(payload.GetGuid("revisionId"), revision => revision with
                    {
                        Status = RevisionStatus.Approved,
                        ApproverUserId = payload.GetString("approverUserId"),
                        ApprovedUtc = payload.GetDateTimeOffset("approvedUtc"),
                        ApprovalOrdinal = ordinal,
                    })
                    with
                    { NextApprovalOrdinal = Math.Max(next.NextApprovalOrdinal, ordinal + 1) };
            }

            // Rejection returns the revision to Draft so the author can rework it (spec §10).
            case EventTypes.RevisionRejected:
                return next.MapRevision(payload.GetGuid("revisionId"), revision => revision with
                {
                    Status = RevisionStatus.Draft,
                    SubmittedUtc = null,
                    RejectionReason = payload.GetString("reason"),
                });

            case EventTypes.RevisionObsoleted:
                return next.MapRevision(payload.GetGuid("revisionId"), revision => revision with
                {
                    Status = RevisionStatus.Obsolete,
                    ObsoletedUtc = payload.GetDateTimeOffset("obsoletedUtc"),
                    SupersededByRevisionId = payload.GetGuid("supersededByRevisionId"),
                });

            case EventTypes.AttachmentAttached:
                return next.MapRevision(payload.GetGuid("revisionId"), revision => revision with
                {
                    // Re-attaching emits another event; the latest one wins.
                    AttachmentEventId = envelope.EventId,
                    AttachmentFileName = payload.GetString("fileName"),
                    AttachmentContentType = payload.GetString("contentType"),
                    AttachmentSizeBytes = payload.TryGet("sizeBytes", out var size) ? size.GetInt32() : null,
                });

            default:
                // Unknown event types are ignored so old streams stay replayable as the model grows.
                return next;
        }
    }

    private ControlledItemState MapRevision(Guid revisionId, Func<RevisionState, RevisionState> map)
    {
        var index = Revisions.FindIndex(revision => revision.RevisionId == revisionId);
        return index < 0 ? this : this with { Revisions = Revisions.SetItem(index, map(Revisions[index])) };
    }
}
