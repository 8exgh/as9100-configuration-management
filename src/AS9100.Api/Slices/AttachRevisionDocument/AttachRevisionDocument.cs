using AS9100.Api.Auth;
using AS9100.Api.Domain;
using AS9100.Api.EventStore;

namespace AS9100.Api.Slices.AttachRevisionDocument;

/// <summary>
/// Spec §7 <c>AttachRevisionDocument</c>. The bytes go into the event row's <c>blob</c> column
/// (spec §6.3) — the only event type in this MVP that uses it. Re-attaching emits another event
/// and the latest one wins; earlier bytes stay in the stream as part of the audit trail.
/// </summary>
public static class AttachRevisionDocumentHandler
{
    /// <summary>Spec §7 gives 413 for oversized payloads; a single blob per event keeps this modest.</summary>
    public const int MaxAttachmentBytes = 10 * 1024 * 1024;

    public static Decision Decide(
        ControlledItemState state,
        Guid revisionId,
        string fileName,
        string contentType,
        byte[] bytes,
        ICurrentUser user)
    {
        if (!state.Exists)
            return Decision.Fail(CommandError.NotFound("Controlled item not found."));

        if (state.FindRevision(revisionId) is not { } revision)
            return Decision.Fail(CommandError.NotFound("Revision not found."));

        if (revision.Status != RevisionStatus.Draft)
            return Decision.Fail(CommandError.Conflict($"Attachments can only be added to a Draft revision; revision {revision.RevisionLabel} is {revision.Status}."));

        if (revision.AuthorUserId != user.UserId && !user.IsInRole(Roles.Admin))
            return Decision.Fail(CommandError.Forbidden("Only the revision's author or an Admin can attach a document."));

        if (bytes.Length == 0)
            return Decision.Fail(CommandError.BadRequest("The uploaded file is empty."));

        if (bytes.Length > MaxAttachmentBytes)
            return Decision.Fail(CommandError.PayloadTooLarge($"Attachments are limited to {MaxAttachmentBytes / (1024 * 1024)} MB."));

        return Decision.Emit(new PendingEvent(
            EventTypes.AttachmentAttached,
            new Events.AttachmentAttached(
                RevisionId: revisionId,
                FileName: fileName,
                ContentType: string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
                SizeBytes: bytes.Length),
            Blob: bytes));
    }

    public static void MapAttachRevisionDocument(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/items/{controlledItemId:guid}/revisions/{revisionId:guid}/attachment", async (
            Guid controlledItemId,
            Guid revisionId,
            IFormFile file,
            ICurrentUser user,
            CommandExecutor executor,
            CancellationToken ct) =>
        {
            // Reject oversized uploads before buffering them, so we return our 413 rather than
            // letting the request body limit surface as a framework error.
            if (file.Length > MaxAttachmentBytes)
            {
                return CommandResult
                    .Fail(CommandError.PayloadTooLarge($"Attachments are limited to {MaxAttachmentBytes / (1024 * 1024)} MB."))
                    .ToHttpResult();
            }

            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, ct);
            var bytes = buffer.ToArray();

            var result = await executor.ExecuteAsync(
                controlledItemId,
                user,
                state => Decide(state, revisionId, file.FileName, file.ContentType, bytes, user),
                ct);

            return result.ToHttpResult();
        })
        .RequireAuthorization()
        .DisableAntiforgery()
        .WithName("AttachRevisionDocument")
        .WithSummary("Attach a document blob to a draft revision.");
}
