using AS9100.Api.Auth;
using AS9100.Api.Domain;
using AS9100.Api.EventStore;

namespace AS9100.Api.Slices.ApproveRevision;

/// <summary>
/// Spec §7 <c>ApproveRevision</c> — where segregation of duties is enforced (spec §5).
///
/// Note this command deliberately permits a transient second <c>Approved</c> revision: approval
/// and obsoletion of the superseded revision are decoupled so the command → query →
/// background-command loop of spec §8 is exercised. The read model resolves the ambiguity by
/// approval ordinal, so no caller ever observes two current revisions.
/// </summary>
public static class ApproveRevisionHandler
{
    public static Decision Decide(ControlledItemState state, Guid revisionId, ICurrentUser user)
    {
        if (!state.Exists)
            return Decision.Fail(CommandError.NotFound("Controlled item not found."));

        if (state.FindRevision(revisionId) is not { } revision)
            return Decision.Fail(CommandError.NotFound("Revision not found."));

        if (revision.Status != RevisionStatus.UnderReview)
            return Decision.Fail(CommandError.Conflict($"Only an UnderReview revision can be approved; revision {revision.RevisionLabel} is {revision.Status}."));

        if (!user.IsInAnyRole(Roles.Approver, Roles.Admin))
            return Decision.Fail(CommandError.Forbidden($"Approving requires the {Roles.Approver} or {Roles.Admin} role."));

        // Segregation of duties — checked after the role check so an unauthorised caller gets 403, not 422.
        if (revision.AuthorUserId == user.UserId)
        {
            return Decision.Fail(CommandError.SegregationOfDuties(
                $"Segregation of duties: '{user.UserId}' authored revision {revision.RevisionLabel} and cannot approve it."));
        }

        return Decision.Emit(new PendingEvent(EventTypes.RevisionApproved, new Events.RevisionApproved(
            RevisionId: revisionId,
            ApproverUserId: user.UserId,
            ApprovedUtc: DateTimeOffset.UtcNow,
            ApprovalOrdinal: state.NextApprovalOrdinal)));
    }

    public static void MapApproveRevision(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/items/{controlledItemId:guid}/revisions/{revisionId:guid}/approve", async (
            Guid controlledItemId,
            Guid revisionId,
            ICurrentUser user,
            CommandExecutor executor,
            CancellationToken ct) =>
        {
            var result = await executor.ExecuteAsync(controlledItemId, user, state => Decide(state, revisionId, user), ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization()
        .WithName("ApproveRevision")
        .WithSummary("Approve a revision under review. The approver must not be its author.");
}
