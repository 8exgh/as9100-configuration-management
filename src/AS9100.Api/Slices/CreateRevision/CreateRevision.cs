using AS9100.Api.Auth;
using AS9100.Api.Domain;
using AS9100.Api.EventStore;

namespace AS9100.Api.Slices.CreateRevision;

public sealed record CreateRevisionRequest(string? ChangeDescription, string? Title);

/// <summary>
/// Spec §7 <c>CreateRevision</c>. The new revision starts as a copy of the current approved
/// revision's metadata — title, change-description seed and attachment reference — or blank if the
/// item has never been approved (spec §3.5). The attachment is inherited by reference via
/// <c>CopiedFromRevisionId</c> rather than by duplicating bytes.
/// </summary>
public static class CreateRevisionHandler
{
    public static Decision Decide(ControlledItemState state, CreateRevisionRequest request, ICurrentUser user, Guid revisionId)
    {
        if (!state.Exists)
            return Decision.Fail(CommandError.NotFound("Controlled item not found."));

        if (!user.IsInAnyRole(Roles.Author, Roles.Admin))
            return Decision.Fail(CommandError.Forbidden($"Creating revisions requires the {Roles.Author} or {Roles.Admin} role."));

        // Only one revision may be in flight at a time.
        if (state.OpenRevision is { } open)
        {
            return Decision.Fail(CommandError.Conflict(
                $"Revision {open.RevisionLabel} is still {open.Status}; close it before starting a new revision."));
        }

        var source = state.CurrentApprovedRevision;

        return Decision.Emit(new PendingEvent(EventTypes.RevisionCreated, new Events.RevisionCreated(
            RevisionId: revisionId,
            RevisionLabel: RevisionLabel.Next(state.LatestRevision?.RevisionLabel),
            AuthorUserId: user.UserId,
            Title: Coalesce(request.Title, source?.Title, state.Title),
            ChangeDescription: Coalesce(request.ChangeDescription, source?.ChangeDescription, string.Empty),
            CreatedUtc: DateTimeOffset.UtcNow,
            CopiedFromRevisionId: source?.RevisionId)));
    }

    private static string Coalesce(params string?[] candidates) =>
        candidates.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate))?.Trim() ?? string.Empty;

    public static void MapCreateRevision(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/items/{controlledItemId:guid}/revisions", async (
            Guid controlledItemId,
            CreateRevisionRequest request,
            ICurrentUser user,
            CommandExecutor executor,
            CancellationToken ct) =>
        {
            var revisionId = Guid.NewGuid();
            var result = await executor.ExecuteAsync(
                controlledItemId, user, state => Decide(state, request, user, revisionId), ct);

            return result.IsSuccess
                ? Results.Json(new { eventSequence = result.EventSequence, revisionId }, statusCode: StatusCodes.Status201Created)
                : result.ToHttpResult();
        })
        .RequireAuthorization()
        .WithName("CreateRevision")
        .WithSummary("Start the next revision, copying the current approved revision's metadata.");
}
