using AS9100.Api.Auth;
using AS9100.Api.Domain;
using AS9100.Api.EventStore;

namespace AS9100.Api.Slices.RegisterControlledItem;

public sealed record RegisterControlledItemRequest(string ItemType, string Title, string? ChangeDescription);

/// <summary>
/// Spec §7 <c>RegisterControlledItem</c>. Emits two events atomically (spec §6.2):
/// <c>ControlledItemRegistered</c> then <c>RevisionCreated</c> for initial draft revision A.
///
/// This is the one command that reads outside its own stream: the controlled ID (spec §4) is a
/// per-type monotonic sequence derived from all prior <c>ControlledItemRegistered</c> events. That
/// read happens inside the append transaction while the global append lock is held, so two
/// concurrent registrations can never derive the same number. The generated ID is written into the
/// payload, so replay is deterministic regardless of how it was originally derived.
/// </summary>
public static class RegisterControlledItemHandler
{
    /// <summary>Pure validation (spec §7): 403 on role, 400 on input.</summary>
    public static CommandError? Validate(RegisterControlledItemRequest request, ICurrentUser user)
    {
        if (!user.IsInAnyRole(Roles.Author, Roles.Admin))
            return CommandError.Forbidden($"Registering controlled items requires the {Roles.Author} or {Roles.Admin} role.");

        if (string.IsNullOrWhiteSpace(request.Title))
            return CommandError.BadRequest("Title is required.");

        if (!Enum.TryParse<ItemType>(request.ItemType, ignoreCase: true, out _))
            return CommandError.BadRequest($"ItemType must be one of: {string.Join(", ", Enum.GetNames<ItemType>())}.");

        return null;
    }

    public static async Task<(CommandResult Result, Guid ControlledItemId)> HandleAsync(
        RegisterControlledItemRequest request,
        ICurrentUser user,
        PostgresEventStore store,
        CancellationToken ct)
    {
        if (Validate(request, user) is { } error)
            return (CommandResult.Fail(error), Guid.Empty);

        var itemType = Enum.Parse<ItemType>(request.ItemType, ignoreCase: true);
        var controlledItemId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var title = request.Title.Trim();

        try
        {
            var sequence = await store.AppendAsync(
                controlledItemId,
                expectedVersion: 0,
                user.UserId,
                async (context, token) =>
                {
                    var existingOfType = await context.CountEventsWithPayloadValueAsync(
                        EventTypes.ControlledItemRegistered, "itemType", itemType.ToString(), token);

                    var controlledId = itemType.FormatControlledId(existingOfType + 1);
                    var now = DateTimeOffset.UtcNow;

                    return
                    [
                        new PendingEvent(EventTypes.ControlledItemRegistered, new Events.ControlledItemRegistered(
                            ControlledItemId: controlledItemId,
                            ItemType: itemType.ToString(),
                            ControlledId: controlledId,
                            Title: title,
                            OwnerUserId: user.UserId)),

                        new PendingEvent(EventTypes.RevisionCreated, new Events.RevisionCreated(
                            RevisionId: revisionId,
                            RevisionLabel: RevisionLabel.First,
                            AuthorUserId: user.UserId,
                            Title: title,
                            ChangeDescription: request.ChangeDescription?.Trim() ?? "Initial issue.",
                            CreatedUtc: now,
                            CopiedFromRevisionId: null)),
                    ];
                },
                ct);

            return (CommandResult.Ok(sequence), controlledItemId);
        }
        catch (ConcurrencyException exception)
        {
            return (CommandResult.Fail(CommandError.Conflict(exception.Message)), Guid.Empty);
        }
    }

    public static void MapRegisterControlledItem(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/items", async (
            RegisterControlledItemRequest request,
            ICurrentUser user,
            PostgresEventStore store,
            CancellationToken ct) =>
        {
            var (result, controlledItemId) = await HandleAsync(request, user, store, ct);

            return result.IsSuccess
                ? Results.Json(
                    new { eventSequence = result.EventSequence, controlledItemId },
                    statusCode: StatusCodes.Status201Created)
                : result.ToHttpResult();
        })
        .RequireAuthorization()
        .WithName("RegisterControlledItem")
        .WithSummary("Register a controlled Document or Part; creates draft revision A.");
}
