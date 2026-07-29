using AS9100.Api.Auth;
using AS9100.Api.Domain;
using AS9100.Api.EventStore;

namespace AS9100.Api.Slices.ObsoleteRevision;

/// <summary>
/// Spec §7 <c>ObsoleteRevision</c>, issued by the background processor (spec §8).
///
/// Obsoleting is only ever a consequence of being superseded: the target must currently be
/// <c>Approved</c> and a later-approved revision must exist. Obsolete revisions are immutable and
/// retained forever (spec §3.5) — nothing in this system deletes a revision.
/// </summary>
public static class ObsoleteRevisionHandler
{
    public static Decision Decide(ControlledItemState state, Guid revisionId, ICurrentUser user)
    {
        if (!state.Exists)
            return Decision.Fail(CommandError.NotFound("Controlled item not found."));

        if (state.FindRevision(revisionId) is not { } revision)
            return Decision.Fail(CommandError.NotFound("Revision not found."));

        if (!user.IsInRole(Roles.Admin))
            return Decision.Fail(CommandError.Forbidden($"Obsoleting requires the {Roles.Admin} role."));

        if (revision.Status != RevisionStatus.Approved)
            return Decision.Fail(CommandError.Conflict($"Only an Approved revision can be obsoleted; revision {revision.RevisionLabel} is {revision.Status}."));

        var current = state.CurrentApprovedRevision;
        if (current is null || current.RevisionId == revision.RevisionId)
        {
            return Decision.Fail(CommandError.Conflict(
                $"Revision {revision.RevisionLabel} is the current approved revision and has not been superseded."));
        }

        return Decision.Emit(new PendingEvent(EventTypes.RevisionObsoleted, new Events.RevisionObsoleted(
            RevisionId: revisionId,
            ObsoletedUtc: DateTimeOffset.UtcNow,
            SupersededByRevisionId: current.RevisionId)));
    }

    public static void MapObsoleteRevision(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/items/{controlledItemId:guid}/revisions/{revisionId:guid}/obsolete", async (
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
        .WithName("ObsoleteRevision")
        .WithSummary("Obsolete a superseded approved revision. Normally issued by the background processor.");
}
