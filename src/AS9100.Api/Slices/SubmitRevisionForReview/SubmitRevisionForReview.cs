using AS9100.Api.Auth;
using AS9100.Api.Domain;
using AS9100.Api.EventStore;

namespace AS9100.Api.Slices.SubmitRevisionForReview;

/// <summary>Spec §7 <c>SubmitRevisionForReview</c>: <c>Draft</c> → <c>UnderReview</c>.</summary>
public static class SubmitRevisionForReviewHandler
{
    public static Decision Decide(ControlledItemState state, Guid revisionId, ICurrentUser user)
    {
        if (!state.Exists)
            return Decision.Fail(CommandError.NotFound("Controlled item not found."));

        if (state.FindRevision(revisionId) is not { } revision)
            return Decision.Fail(CommandError.NotFound("Revision not found."));

        if (revision.Status != RevisionStatus.Draft)
            return Decision.Fail(CommandError.Conflict($"Only a Draft revision can be submitted; revision {revision.RevisionLabel} is {revision.Status}."));

        if (revision.AuthorUserId != user.UserId && !user.IsInRole(Roles.Admin))
            return Decision.Fail(CommandError.Forbidden("Only the revision's author or an Admin can submit it for review."));

        return Decision.Emit(new PendingEvent(EventTypes.RevisionSubmittedForReview,
            new Events.RevisionSubmittedForReview(revisionId, DateTimeOffset.UtcNow)));
    }

    public static void MapSubmitRevisionForReview(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/items/{controlledItemId:guid}/revisions/{revisionId:guid}/submit", async (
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
        .WithName("SubmitRevisionForReview")
        .WithSummary("Submit a draft revision for review.");
}
