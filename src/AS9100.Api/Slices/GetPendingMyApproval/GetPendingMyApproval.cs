using AS9100.Api.Auth;
using AS9100.Api.Domain;
using AS9100.Api.ReadModel;

namespace AS9100.Api.Slices.GetPendingMyApproval;

public sealed record PendingApproval(
    Guid ControlledItemId,
    string ControlledId,
    string ItemType,
    string ItemTitle,
    Guid RevisionId,
    string RevisionLabel,
    string ChangeDescription,
    string AuthorUserId,
    DateTimeOffset? SubmittedUtc);

/// <summary>
/// Spec §9 <c>GetPendingMyApproval</c>: everything under review that this user could actually
/// approve. Revisions they authored are excluded here as well as rejected at the command, so the
/// UI never offers an action that would come back 422 (spec §5).
/// </summary>
public static class GetPendingMyApprovalHandler
{
    public static IReadOnlyList<PendingApproval> Project(IReadOnlyDictionary<Guid, ControlledItemState> items, string userId) =>
        [.. items.Values
            .Where(item => item.Exists)
            .SelectMany(item => item.Revisions
                .Where(revision => revision.Status == RevisionStatus.UnderReview && revision.AuthorUserId != userId)
                .Select(revision => new PendingApproval(
                    ControlledItemId: item.ControlledItemId,
                    ControlledId: item.ControlledId,
                    ItemType: item.ItemType.ToString(),
                    ItemTitle: item.Title,
                    RevisionId: revision.RevisionId,
                    RevisionLabel: revision.RevisionLabel,
                    ChangeDescription: revision.ChangeDescription,
                    AuthorUserId: revision.AuthorUserId,
                    SubmittedUtc: revision.SubmittedUtc)))
            .OrderBy(pending => pending.SubmittedUtc ?? DateTimeOffset.MaxValue)];

    public static void MapGetPendingMyApproval(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/queries/pending-my-approval", (
            long? minEventSequence,
            ICurrentUser user,
            ReadModelStore readModel,
            CancellationToken ct) => readModel.QueryAsync(minEventSequence, items => Project(items, user.UserId), ct))
        .RequireAuthorization()
        .WithName("GetPendingMyApproval")
        .WithSummary("Revisions under review that the calling user is eligible to approve.");
}
