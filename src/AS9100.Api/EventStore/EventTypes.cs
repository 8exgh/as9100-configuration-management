namespace AS9100.Api.EventStore;

/// <summary>Event type discriminator strings (spec §6.1). Persisted — never rename.</summary>
public static class EventTypes
{
    public const string ControlledItemRegistered = nameof(ControlledItemRegistered);
    public const string RevisionCreated = nameof(RevisionCreated);
    public const string RevisionSubmittedForReview = nameof(RevisionSubmittedForReview);
    public const string RevisionApproved = nameof(RevisionApproved);
    public const string RevisionRejected = nameof(RevisionRejected);
    public const string RevisionObsoleted = nameof(RevisionObsoleted);
    public const string AttachmentAttached = nameof(AttachmentAttached);
}
