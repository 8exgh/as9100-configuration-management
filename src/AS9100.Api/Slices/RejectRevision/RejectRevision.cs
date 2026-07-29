using AS9100.Api.Auth;
using AS9100.Api.Domain;
using AS9100.Api.EventStore;

namespace AS9100.Api.Slices.RejectRevision;

public sealed record RejectRevisionRequest(string Reason);

/// <summary>Spec §7 <c>RejectRevision</c>: <c>UnderReview</c> → back to <c>Draft</c> (spec §10).</summary>
public static class RejectRevisionHandler
{
    public static Decision Decide(ControlledItemState state, Guid revisionId, RejectRevisionRequest request, ICurrentUser user)
    {
        if (!state.Exists)
            return Decision.Fail(CommandError.NotFound("Controlled item not found."));

        if (state.FindRevision(revisionId) is not { } revision)
            return Decision.Fail(CommandError.NotFound("Revision not found."));

        if (revision.Status != RevisionStatus.UnderReview)
            return Decision.Fail(CommandError.Conflict($"Only an UnderReview revision can be rejected; revision {revision.RevisionLabel} is {revision.Status}."));

        if (!user.IsInAnyRole(Roles.Reviewer, Roles.Approver, Roles.Admin))
            return Decision.Fail(CommandError.Forbidden($"Rejecting requires the {Roles.Reviewer}, {Roles.Approver} or {Roles.Admin} role."));

        if (string.IsNullOrWhiteSpace(request.Reason))
            return Decision.Fail(CommandError.BadRequest("A rejection reason is required."));

        return Decision.Emit(new PendingEvent(EventTypes.RevisionRejected, new Events.RevisionRejected(
            RevisionId: revisionId,
            ReviewerUserId: user.UserId,
            Reason: request.Reason.Trim(),
            RejectedUtc: DateTimeOffset.UtcNow)));
    }

    public static void MapRejectRevision(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/items/{controlledItemId:guid}/revisions/{revisionId:guid}/reject", async (
            Guid controlledItemId,
            Guid revisionId,
            RejectRevisionRequest request,
            ICurrentUser user,
            CommandExecutor executor,
            CancellationToken ct) =>
        {
            var result = await executor.ExecuteAsync(controlledItemId, user, state => Decide(state, revisionId, request, user), ct);
            return result.ToHttpResult();
        })
        .RequireAuthorization()
        .WithName("RejectRevision")
        .WithSummary("Reject a revision under review, returning it to Draft.");
}
