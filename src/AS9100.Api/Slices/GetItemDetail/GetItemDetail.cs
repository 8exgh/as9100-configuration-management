using AS9100.Api.Domain;
using AS9100.Api.ReadModel;

namespace AS9100.Api.Slices.GetItemDetail;

public sealed record RevisionDetail(
    Guid RevisionId,
    string RevisionLabel,
    string Status,
    string Title,
    string ChangeDescription,
    string AuthorUserId,
    string? ApproverUserId,
    string? RejectionReason,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? SubmittedUtc,
    DateTimeOffset? ApprovedUtc,
    DateTimeOffset? ObsoletedUtc,
    Guid? SupersededByRevisionId,
    Guid? CopiedFromRevisionId,
    bool HasAttachment,
    string? AttachmentFileName,
    string? AttachmentContentType,
    int? AttachmentSizeBytes,
    bool AttachmentInherited);

public sealed record ItemDetail(
    Guid ControlledItemId,
    string ControlledId,
    string ItemType,
    string Title,
    string OwnerUserId,
    Guid? CurrentApprovedRevisionId,
    IReadOnlyList<RevisionDetail> Revisions);

/// <summary>
/// Spec §9 <c>GetItemDetail</c>: the item plus its complete ordered revision history.
/// Obsolete revisions are always included — they are retained forever and must stay retrievable
/// (spec §3.5, acceptance criterion 5).
/// </summary>
public static class GetItemDetailHandler
{
    public static ItemDetail? Project(IReadOnlyDictionary<Guid, ControlledItemState> items, Guid controlledItemId)
    {
        if (!items.TryGetValue(controlledItemId, out var item) || !item.Exists)
            return null;

        var revisions = item.Revisions
            .OrderBy(revision => RevisionLabel.ToOrdinal(revision.RevisionLabel))
            .Select(revision =>
            {
                var attachment = item.ResolveAttachment(revision.RevisionId);

                return new RevisionDetail(
                    RevisionId: revision.RevisionId,
                    RevisionLabel: revision.RevisionLabel,
                    Status: revision.Status.ToString(),
                    Title: revision.Title,
                    ChangeDescription: revision.ChangeDescription,
                    AuthorUserId: revision.AuthorUserId,
                    ApproverUserId: revision.ApproverUserId,
                    RejectionReason: revision.RejectionReason,
                    CreatedUtc: revision.CreatedUtc,
                    SubmittedUtc: revision.SubmittedUtc,
                    ApprovedUtc: revision.ApprovedUtc,
                    ObsoletedUtc: revision.ObsoletedUtc,
                    SupersededByRevisionId: revision.SupersededByRevisionId,
                    CopiedFromRevisionId: revision.CopiedFromRevisionId,
                    HasAttachment: attachment is not null,
                    AttachmentFileName: attachment?.FileName,
                    AttachmentContentType: attachment?.ContentType,
                    AttachmentSizeBytes: revision.AttachmentSizeBytes,
                    // True when the revision serves bytes copied from the revision it was based on.
                    AttachmentInherited: attachment is not null && revision.AttachmentEventId is null);
            })
            .ToList();

        return new ItemDetail(
            ControlledItemId: item.ControlledItemId,
            ControlledId: item.ControlledId,
            ItemType: item.ItemType.ToString(),
            Title: item.Title,
            OwnerUserId: item.OwnerUserId,
            CurrentApprovedRevisionId: item.CurrentApprovedRevision?.RevisionId,
            Revisions: revisions);
    }

    public static void MapGetItemDetail(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/items/{controlledItemId:guid}", async (
            Guid controlledItemId,
            long? minEventSequence,
            ReadModelStore readModel,
            CancellationToken ct) =>
        {
            var result = await readModel.QueryAsync(minEventSequence, items => Project(items, controlledItemId), ct);

            // Distinguish "read model caught up, item genuinely absent" from a timeout.
            return result is IValueHttpResult { Value: null } ? Results.NotFound() : result;
        })
        .RequireAuthorization()
        .WithName("GetItemDetail")
        .WithSummary("Full item with its complete revision history, including obsolete revisions.");
}
