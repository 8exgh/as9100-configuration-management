using AS9100.Api.Auth;
using AS9100.Api.Domain;
using AS9100.Api.EventStore;
using AS9100.Api.Slices.ApproveRevision;
using AS9100.Api.Slices.AttachRevisionDocument;
using AS9100.Api.Slices.CreateRevision;
using AS9100.Api.Slices.ObsoleteRevision;
using AS9100.Api.Slices.RejectRevision;
using AS9100.Api.Slices.SubmitRevisionForReview;

namespace AS9100.Tests.Aggregate;

/// <summary>
/// Given/When/Then specs over the pure <c>Decide</c> functions: given a stream of events, when a
/// command is issued, then these events are emitted — or this typed error is returned. No HTTP,
/// no database, so every rule in spec §7 is pinned down cheaply.
/// </summary>
public class RevisionLifecycleSpecs
{
    private static readonly ICurrentUser Alice = CurrentUser.From("alice", Roles.Author);
    private static readonly ICurrentUser Bob = CurrentUser.From("bob", Roles.Approver);
    private static readonly ICurrentUser Carol = CurrentUser.From("carol", Roles.Reviewer);
    private static readonly ICurrentUser AuthorApprover = CurrentUser.From("dave", Roles.Author, Roles.Approver);
    private static readonly ICurrentUser Admin = CurrentUser.From("admin", Roles.Admin);

    private static CommandErrorKind? KindOf(Decision decision) => decision.Error?.Kind;

    // ---------- CreateRevision ----------

    [Fact]
    public void CreateRevision_on_unknown_item_is_not_found()
    {
        var decision = CreateRevisionHandler.Decide(ControlledItemState.Empty, new CreateRevisionRequest(null, null), Alice, Guid.NewGuid());

        Assert.Equal(CommandErrorKind.NotFound, KindOf(decision));
    }

    [Fact]
    public void CreateRevision_requires_the_Author_role()
    {
        var revision = Guid.NewGuid();
        var state = ItemStream.Registered().WithRevision(revision).Approved(revision, "bob").State;

        var decision = CreateRevisionHandler.Decide(state, new CreateRevisionRequest(null, null), Carol, Guid.NewGuid());

        Assert.Equal(CommandErrorKind.Forbidden, KindOf(decision));
    }

    [Theory]
    [InlineData(false)] // Draft
    [InlineData(true)]  // UnderReview
    public void CreateRevision_conflicts_while_another_revision_is_open(bool submitted)
    {
        var revision = Guid.NewGuid();
        var stream = ItemStream.Registered().WithRevision(revision);
        if (submitted)
            stream = stream.Submitted(revision);

        var decision = CreateRevisionHandler.Decide(stream.State, new CreateRevisionRequest(null, null), Alice, Guid.NewGuid());

        Assert.Equal(CommandErrorKind.Conflict, KindOf(decision));
    }

    [Fact]
    public void CreateRevision_copies_the_current_approved_revisions_metadata_and_takes_the_next_label()
    {
        var revisionA = Guid.NewGuid();
        var state = ItemStream.Registered()
            .WithRevision(revisionA, title: "Quality Manual", changeDescription: "Initial issue.")
            .Attached(revisionA)
            .Submitted(revisionA)
            .Approved(revisionA)
            .State;

        var decision = CreateRevisionHandler.Decide(state, new CreateRevisionRequest(null, null), Alice, Guid.NewGuid());

        Assert.True(decision.IsSuccess);
        var created = Assert.IsType<Events.RevisionCreated>(Assert.Single(decision.Events).Payload);
        Assert.Equal("B", created.RevisionLabel);
        Assert.Equal("Quality Manual", created.Title);
        Assert.Equal("Initial issue.", created.ChangeDescription);
        Assert.Equal(revisionA, created.CopiedFromRevisionId);
    }

    [Fact]
    public void CreateRevision_has_nothing_to_copy_when_no_revision_is_currently_approved()
    {
        var revisionA = Guid.NewGuid();
        var revisionB = Guid.NewGuid();
        var state = ItemStream.Registered()
            .WithRevision(revisionA)
            .Submitted(revisionA)
            .Approved(revisionA)
            .Obsoleted(revisionA, revisionB)
            .State;

        var decision = CreateRevisionHandler.Decide(state, new CreateRevisionRequest(null, null), Alice, Guid.NewGuid());

        Assert.True(decision.IsSuccess);
        var created = Assert.IsType<Events.RevisionCreated>(Assert.Single(decision.Events).Payload);
        Assert.Equal("B", created.RevisionLabel);
        Assert.Null(created.CopiedFromRevisionId);
    }

    // ---------- SubmitRevisionForReview ----------

    [Fact]
    public void Submit_requires_the_revision_to_be_a_draft()
    {
        var revision = Guid.NewGuid();
        var state = ItemStream.Registered().WithRevision(revision).Submitted(revision).State;

        Assert.Equal(CommandErrorKind.Conflict, KindOf(SubmitRevisionForReviewHandler.Decide(state, revision, Alice)));
    }

    [Fact]
    public void Submit_is_restricted_to_the_author_or_an_Admin()
    {
        var revision = Guid.NewGuid();
        var state = ItemStream.Registered().WithRevision(revision, author: "alice").State;

        Assert.Equal(CommandErrorKind.Forbidden, KindOf(SubmitRevisionForReviewHandler.Decide(state, revision, Bob)));
        Assert.True(SubmitRevisionForReviewHandler.Decide(state, revision, Admin).IsSuccess);
        Assert.True(SubmitRevisionForReviewHandler.Decide(state, revision, Alice).IsSuccess);
    }

    [Fact]
    public void Submit_of_an_unknown_revision_is_not_found()
    {
        var state = ItemStream.Registered().WithRevision(Guid.NewGuid()).State;

        Assert.Equal(CommandErrorKind.NotFound, KindOf(SubmitRevisionForReviewHandler.Decide(state, Guid.NewGuid(), Alice)));
    }

    // ---------- ApproveRevision ----------

    [Fact]
    public void Approve_requires_the_revision_to_be_under_review()
    {
        var revision = Guid.NewGuid();
        var state = ItemStream.Registered().WithRevision(revision).State;

        Assert.Equal(CommandErrorKind.Conflict, KindOf(ApproveRevisionHandler.Decide(state, revision, Bob)));
    }

    [Fact]
    public void Approve_requires_the_Approver_role()
    {
        var revision = Guid.NewGuid();
        var state = ItemStream.Registered().WithRevision(revision).Submitted(revision).State;

        Assert.Equal(CommandErrorKind.Forbidden, KindOf(ApproveRevisionHandler.Decide(state, revision, Carol)));
    }

    [Fact]
    public void Approve_rejects_the_author_even_when_they_hold_the_Approver_role()
    {
        var revision = Guid.NewGuid();
        var state = ItemStream.Registered().WithRevision(revision, author: "dave").Submitted(revision, "dave").State;

        var decision = ApproveRevisionHandler.Decide(state, revision, AuthorApprover);

        Assert.Equal(CommandErrorKind.SegregationOfDuties, KindOf(decision));
    }

    [Fact]
    public void Approve_checks_the_role_before_segregation_of_duties()
    {
        // A caller who is the author but lacks the Approver role gets 403, not 422 — the role gate
        // is the coarser failure and comes first (spec §7).
        var revision = Guid.NewGuid();
        var state = ItemStream.Registered().WithRevision(revision, author: "alice").Submitted(revision).State;

        Assert.Equal(CommandErrorKind.Forbidden, KindOf(ApproveRevisionHandler.Decide(state, revision, Alice)));
    }

    [Fact]
    public void Approve_stamps_a_monotonic_approval_ordinal()
    {
        var revisionA = Guid.NewGuid();
        var revisionB = Guid.NewGuid();
        var state = ItemStream.Registered()
            .WithRevision(revisionA).Submitted(revisionA).Approved(revisionA)
            .WithRevision(revisionB, label: "B").Submitted(revisionB)
            .State;

        var decision = ApproveRevisionHandler.Decide(state, revisionB, Bob);

        var approved = Assert.IsType<Events.RevisionApproved>(Assert.Single(decision.Events).Payload);
        Assert.Equal(2, approved.ApprovalOrdinal);
    }

    // ---------- RejectRevision ----------

    [Fact]
    public void Reject_requires_a_reason()
    {
        var revision = Guid.NewGuid();
        var state = ItemStream.Registered().WithRevision(revision).Submitted(revision).State;

        Assert.Equal(CommandErrorKind.BadRequest, KindOf(RejectRevisionHandler.Decide(state, revision, new RejectRevisionRequest("   "), Bob)));
    }

    [Fact]
    public void Reject_returns_the_revision_to_draft()
    {
        var revision = Guid.NewGuid();
        var stream = ItemStream.Registered().WithRevision(revision).Submitted(revision);

        var decision = RejectRevisionHandler.Decide(stream.State, revision, new RejectRevisionRequest("Missing tolerances."), Carol);

        Assert.True(decision.IsSuccess);
        var rejected = Assert.IsType<Events.RevisionRejected>(Assert.Single(decision.Events).Payload);
        Assert.Equal("Missing tolerances.", rejected.Reason);

        // Fold the rejection back in: the revision returns to Draft and can be resubmitted (spec §10).
        var after = stream.Rejected(revision).State.FindRevision(revision)!;
        Assert.Equal(RevisionStatus.Draft, after.Status);
        Assert.Null(after.SubmittedUtc);
        Assert.Equal("Missing tolerances.", after.RejectionReason);
    }

    // ---------- ObsoleteRevision ----------

    [Fact]
    public void Obsolete_is_refused_while_the_revision_is_still_current()
    {
        var revision = Guid.NewGuid();
        var state = ItemStream.Registered().WithRevision(revision).Submitted(revision).Approved(revision).State;

        Assert.Equal(CommandErrorKind.Conflict, KindOf(ObsoleteRevisionHandler.Decide(state, revision, CurrentUserExtensions.SystemPrincipal)));
    }

    [Fact]
    public void Obsolete_points_the_superseded_revision_at_the_one_that_replaced_it()
    {
        var revisionA = Guid.NewGuid();
        var revisionB = Guid.NewGuid();
        var state = ItemStream.Registered()
            .WithRevision(revisionA).Submitted(revisionA).Approved(revisionA)
            .WithRevision(revisionB, label: "B").Submitted(revisionB).Approved(revisionB)
            .State;

        var decision = ObsoleteRevisionHandler.Decide(state, revisionA, CurrentUserExtensions.SystemPrincipal);

        var obsoleted = Assert.IsType<Events.RevisionObsoleted>(Assert.Single(decision.Events).Payload);
        Assert.Equal(revisionA, obsoleted.RevisionId);
        Assert.Equal(revisionB, obsoleted.SupersededByRevisionId);
    }

    [Fact]
    public void Obsolete_requires_the_Admin_role_which_the_system_principal_carries()
    {
        var revisionA = Guid.NewGuid();
        var revisionB = Guid.NewGuid();
        var state = ItemStream.Registered()
            .WithRevision(revisionA).Submitted(revisionA).Approved(revisionA)
            .WithRevision(revisionB, label: "B").Submitted(revisionB).Approved(revisionB)
            .State;

        Assert.Equal(CommandErrorKind.Forbidden, KindOf(ObsoleteRevisionHandler.Decide(state, revisionA, Bob)));
        Assert.True(ObsoleteRevisionHandler.Decide(state, revisionA, CurrentUserExtensions.SystemPrincipal).IsSuccess);
    }

    // ---------- AttachRevisionDocument ----------

    [Fact]
    public void Attach_is_only_allowed_on_a_draft_revision()
    {
        var revision = Guid.NewGuid();
        var state = ItemStream.Registered().WithRevision(revision).Submitted(revision).State;

        var decision = AttachRevisionDocumentHandler.Decide(state, revision, "spec.pdf", "application/pdf", [1, 2, 3], Alice);

        Assert.Equal(CommandErrorKind.Conflict, KindOf(decision));
    }

    [Fact]
    public void Attach_rejects_a_payload_over_the_limit()
    {
        var revision = Guid.NewGuid();
        var state = ItemStream.Registered().WithRevision(revision).State;
        var oversized = new byte[AttachRevisionDocumentHandler.MaxAttachmentBytes + 1];

        var decision = AttachRevisionDocumentHandler.Decide(state, revision, "big.pdf", "application/pdf", oversized, Alice);

        Assert.Equal(CommandErrorKind.PayloadTooLarge, KindOf(decision));
    }

    [Fact]
    public void Attach_carries_the_bytes_on_the_event()
    {
        var revision = Guid.NewGuid();
        var state = ItemStream.Registered().WithRevision(revision).State;
        byte[] bytes = [1, 2, 3, 4];

        var decision = AttachRevisionDocumentHandler.Decide(state, revision, "spec.pdf", "application/pdf", bytes, Alice);

        var pending = Assert.Single(decision.Events);
        Assert.Equal(bytes, pending.Blob);
        Assert.Equal(EventTypes.AttachmentAttached, pending.EventType);
    }
}
