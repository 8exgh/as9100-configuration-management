using AS9100.Api.Domain;
using AS9100.Api.ReadModel;

namespace AS9100.Api.Slices.GetRegister;

/// <summary>
/// A row of the controlled item register. The approved fields are null until the item's first
/// approval; the open fields expose the in-flight revision so the register is usable before then.
/// </summary>
public sealed record RegisterRow(
    Guid ControlledItemId,
    string ControlledId,
    string ItemType,
    string Title,
    string OwnerUserId,
    string? ApprovedRevisionLabel,
    string? ApprovedRevisionStatus,
    string? OpenRevisionLabel,
    string? OpenRevisionStatus,
    int RevisionCount);

/// <summary>Spec §9 <c>GetRegister</c>: every controlled item with its current approved revision.</summary>
public static class GetRegisterHandler
{
    public static IReadOnlyList<RegisterRow> Project(IReadOnlyDictionary<Guid, ControlledItemState> items) =>
        [.. items.Values
            .Where(item => item.Exists)
            .OrderBy(item => item.ControlledId, StringComparer.Ordinal)
            .Select(item =>
            {
                var approved = item.CurrentApprovedRevision;
                var open = item.OpenRevision;

                return new RegisterRow(
                    ControlledItemId: item.ControlledItemId,
                    ControlledId: item.ControlledId,
                    ItemType: item.ItemType.ToString(),
                    Title: item.Title,
                    OwnerUserId: item.OwnerUserId,
                    ApprovedRevisionLabel: approved?.RevisionLabel,
                    ApprovedRevisionStatus: approved?.Status.ToString(),
                    OpenRevisionLabel: open?.RevisionLabel,
                    OpenRevisionStatus: open?.Status.ToString(),
                    RevisionCount: item.Revisions.Count);
            })];

    public static void MapGetRegister(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/register", (
            long? minEventSequence,
            ReadModelStore readModel,
            CancellationToken ct) => readModel.QueryAsync(minEventSequence, Project, ct))
        .RequireAuthorization()
        .WithName("GetRegister")
        .WithSummary("List all controlled items with their current approved revision.");
}
