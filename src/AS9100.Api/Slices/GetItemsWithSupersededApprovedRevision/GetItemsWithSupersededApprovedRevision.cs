using AS9100.Api.Domain;
using AS9100.Api.ReadModel;

namespace AS9100.Api.Slices.GetItemsWithSupersededApprovedRevision;

public sealed record SupersededApprovedRevision(
    Guid ControlledItemId,
    string ControlledId,
    Guid SupersededRevisionId,
    string SupersededRevisionLabel,
    Guid SupersededByRevisionId,
    string SupersededByRevisionLabel);

/// <summary>
/// Spec §9 <c>GetItemsWithSupersededApprovedRevision</c> — internal work list for the background
/// processor (spec §8). An item appears here only while it transiently has more than one
/// <c>Approved</c> revision; once the processor's <c>ObsoleteRevision</c> event lands, the next
/// projection drops it from the list.
/// </summary>
public static class GetItemsWithSupersededApprovedRevisionHandler
{
    public static IReadOnlyList<SupersededApprovedRevision> Project(IReadOnlyDictionary<Guid, ControlledItemState> items) =>
        [.. items.Values
            .Where(item => item.Exists)
            .SelectMany(item =>
            {
                var current = item.CurrentApprovedRevision;
                return current is null
                    ? []
                    : item.SupersededApprovedRevisions.Select(superseded => new SupersededApprovedRevision(
                        ControlledItemId: item.ControlledItemId,
                        ControlledId: item.ControlledId,
                        SupersededRevisionId: superseded.RevisionId,
                        SupersededRevisionLabel: superseded.RevisionLabel,
                        SupersededByRevisionId: current.RevisionId,
                        SupersededByRevisionLabel: current.RevisionLabel));
            })];

    public static void MapGetItemsWithSupersededApprovedRevision(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/internal/superseded", (
            long? minEventSequence,
            ReadModelStore readModel,
            CancellationToken ct) => readModel.QueryAsync(minEventSequence, Project, ct))
        .RequireAuthorization()
        .WithName("GetItemsWithSupersededApprovedRevision")
        .WithSummary("Internal: items with more than one approved revision, awaiting auto-obsoletion.");
}
