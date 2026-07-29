using AS9100.Api.Domain;

namespace AS9100.Tests.Aggregate;

/// <summary>Specs for identification, labelling and the transient two-approved window.</summary>
public class AggregateStateSpecs
{
    [Theory]
    [InlineData(ItemType.Document, 1, "DOC-000001")]
    [InlineData(ItemType.Document, 123, "DOC-000123")]
    [InlineData(ItemType.Part, 1, "PRT-000001")]
    [InlineData(ItemType.Part, 999999, "PRT-999999")]
    public void Controlled_ids_are_prefixed_and_zero_padded_to_six_digits(ItemType itemType, int sequence, string expected) =>
        Assert.Equal(expected, itemType.FormatControlledId(sequence));

    [Theory]
    [InlineData(null, "A")]
    [InlineData("A", "B")]
    [InlineData("Y", "Z")]
    [InlineData("Z", "AA")]   // keeps going past 26 revisions instead of running out
    [InlineData("AA", "AB")]
    [InlineData("AZ", "BA")]
    [InlineData("ZZ", "AAA")]
    public void Revision_labels_are_strictly_monotonic(string? previous, string expected) =>
        Assert.Equal(expected, RevisionLabel.Next(previous));

    [Fact]
    public void Revision_labels_round_trip_through_their_ordinal()
    {
        var label = (string?)null;
        for (var ordinal = 1; ordinal <= 800; ordinal++)
        {
            label = RevisionLabel.Next(label);
            Assert.Equal(ordinal, RevisionLabel.ToOrdinal(label));
            Assert.Equal(label, RevisionLabel.FromOrdinal(ordinal));
        }
    }

    [Fact]
    public void The_most_recently_approved_revision_is_current_during_the_transient_two_approved_window()
    {
        var revisionA = Guid.NewGuid();
        var revisionB = Guid.NewGuid();

        // Spec §8 permits both A and B to be Approved until the background processor catches up.
        var state = ItemStream.Registered()
            .WithRevision(revisionA).Submitted(revisionA).Approved(revisionA)
            .WithRevision(revisionB, label: "B").Submitted(revisionB).Approved(revisionB)
            .State;

        Assert.Equal(2, state.Revisions.Count(revision => revision.Status == RevisionStatus.Approved));
        Assert.Equal(revisionB, state.CurrentApprovedRevision!.RevisionId);
        Assert.Equal(revisionA, Assert.Single(state.SupersededApprovedRevisions).RevisionId);
    }

    [Fact]
    public void Once_the_prior_revision_is_obsoleted_exactly_one_revision_is_approved()
    {
        var revisionA = Guid.NewGuid();
        var revisionB = Guid.NewGuid();

        var state = ItemStream.Registered()
            .WithRevision(revisionA).Submitted(revisionA).Approved(revisionA)
            .WithRevision(revisionB, label: "B").Submitted(revisionB).Approved(revisionB)
            .Obsoleted(revisionA, revisionB)
            .State;

        Assert.Single(state.Revisions, revision => revision.Status == RevisionStatus.Approved);
        Assert.Empty(state.SupersededApprovedRevisions);

        // Obsolete revisions are retained forever, not deleted (spec §3.5).
        var obsolete = state.FindRevision(revisionA)!;
        Assert.Equal(RevisionStatus.Obsolete, obsolete.Status);
        Assert.Equal(revisionB, obsolete.SupersededByRevisionId);
        Assert.NotNull(obsolete.ObsoletedUtc);
    }

    [Fact]
    public void A_revision_inherits_its_source_revisions_attachment_until_it_attaches_its_own()
    {
        var revisionA = Guid.NewGuid();
        var revisionB = Guid.NewGuid();

        var inherited = ItemStream.Registered()
            .WithRevision(revisionA)
            .Attached(revisionA, "manual-a.pdf")
            .Submitted(revisionA).Approved(revisionA)
            .WithRevision(revisionB, label: "B", copiedFrom: revisionA);

        // B has no attachment event of its own but resolves to A's bytes.
        var beforeOwnUpload = inherited.State;
        Assert.True(beforeOwnUpload.HasAttachment(revisionB));
        Assert.Equal("manual-a.pdf", beforeOwnUpload.ResolveAttachment(revisionB)!.Value.FileName);
        Assert.Null(beforeOwnUpload.FindRevision(revisionB)!.AttachmentEventId);

        // Once B uploads its own, that wins — and A still resolves to its own bytes.
        var afterOwnUpload = inherited.Attached(revisionB, "manual-b.pdf").State;
        Assert.Equal("manual-b.pdf", afterOwnUpload.ResolveAttachment(revisionB)!.Value.FileName);
        Assert.Equal("manual-a.pdf", afterOwnUpload.ResolveAttachment(revisionA)!.Value.FileName);
    }

    [Fact]
    public void Only_one_revision_is_ever_open_at_a_time()
    {
        var revisionA = Guid.NewGuid();
        var state = ItemStream.Registered().WithRevision(revisionA).State;

        Assert.Equal(revisionA, state.OpenRevision!.RevisionId);
        Assert.Equal(RevisionStatus.Draft, state.OpenRevision.Status);
        Assert.Null(state.CurrentApprovedRevision);
    }
}
