using AS9100.Api.EventStore;
using AS9100.Api.ReadModel;

namespace AS9100.Api.Slices.DownloadAttachment;

/// <summary>
/// Serves the bytes behind a revision's attachment (acceptance criterion 8).
///
/// The read model only resolves <em>which</em> event holds the bytes — including walking the copy
/// chain when a revision inherited its attachment from the revision it was based on. The bytes
/// themselves are streamed from the write model, so the in-memory projection never grows with
/// document size.
/// </summary>
public static class DownloadAttachmentHandler
{
    public static void MapDownloadAttachment(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/items/{controlledItemId:guid}/revisions/{revisionId:guid}/attachment", async (
            Guid controlledItemId,
            Guid revisionId,
            long? minEventSequence,
            ReadModelStore readModel,
            PostgresEventStore store,
            CancellationToken ct) =>
        {
            (Guid EventId, string FileName, string ContentType)? attachment;
            try
            {
                attachment = await readModel.ProjectAsync(
                    minEventSequence,
                    items => items.TryGetValue(controlledItemId, out var item) ? item.ResolveAttachment(revisionId) : null,
                    ct);
            }
            catch (ReadModelTimeoutException exception)
            {
                return Results.Problem(
                    title: "ReadModelTimeout",
                    detail: exception.Message,
                    statusCode: StatusCodes.Status504GatewayTimeout);
            }

            if (attachment is not { } resolved)
                return Results.NotFound();

            var bytes = await store.ReadBlobAsync(resolved.EventId, ct);
            return bytes is null
                ? Results.NotFound()
                : Results.File(bytes, resolved.ContentType, resolved.FileName);
        })
        .RequireAuthorization()
        .WithName("DownloadAttachment")
        .WithSummary("Download the document attached to (or inherited by) a revision.");
}
