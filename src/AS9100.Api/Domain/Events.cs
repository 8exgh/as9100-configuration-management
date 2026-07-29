namespace AS9100.Api.Domain;

/// <summary>
/// Event payload shapes (spec §6.1). Serialised to camelCase JSON in the <c>payload</c> column.
/// These are the persisted contract — add fields, never rename or remove them.
/// </summary>
public static class Events
{
    public sealed record ControlledItemRegistered(
        Guid ControlledItemId,
        string ItemType,
        string ControlledId,
        string Title,
        string OwnerUserId);

    public sealed record RevisionCreated(
        Guid RevisionId,
        string RevisionLabel,
        string AuthorUserId,
        string Title,
        string ChangeDescription,
        DateTimeOffset CreatedUtc,
        Guid? CopiedFromRevisionId);

    public sealed record RevisionSubmittedForReview(
        Guid RevisionId,
        DateTimeOffset SubmittedUtc);

    /// <summary>
    /// <c>ApprovalOrdinal</c> is not in the spec's payload list. It is required because spec §8
    /// permits a transient two-approved window and resolves it by "newest ApprovedUtc" — a wall
    /// clock tie or skew would make the current approved revision ambiguous. A monotonic ordinal
    /// assigned in event order makes it deterministic under replay.
    /// </summary>
    public sealed record RevisionApproved(
        Guid RevisionId,
        string ApproverUserId,
        DateTimeOffset ApprovedUtc,
        int ApprovalOrdinal);

    public sealed record RevisionRejected(
        Guid RevisionId,
        string ReviewerUserId,
        string Reason,
        DateTimeOffset RejectedUtc);

    public sealed record RevisionObsoleted(
        Guid RevisionId,
        DateTimeOffset ObsoletedUtc,
        Guid SupersededByRevisionId);

    /// <summary>Bytes live in the event row's <c>blob</c> column, not in this payload (spec §6.3).</summary>
    public sealed record AttachmentAttached(
        Guid RevisionId,
        string FileName,
        string ContentType,
        int SizeBytes);
}
