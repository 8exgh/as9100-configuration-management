using System.Net;
using System.Text;
using System.Text.Json;
using AS9100.Api.Auth;
using AS9100.Api.Slices.GetItemDetail;
using AS9100.Api.Slices.GetItemsWithSupersededApprovedRevision;
using AS9100.Api.Slices.GetPendingMyApproval;
using AS9100.Api.Slices.GetRegister;

namespace AS9100.Tests.Integration;

/// <summary>
/// One test per acceptance criterion in spec §12, driven through the real HTTP surface against a
/// real Postgres. Personas: alice authors, bob approves, carol reviews, dave both authors and
/// approves (needed to reach the 422 path rather than the 403 path).
/// </summary>
[Collection(nameof(ApiCollection))]
public class AcceptanceCriteriaTests(ApiFixture fixture)
{
    private Task<ApiClient> AliceAsync() => fixture.SignInAsync(Unique("alice"), Roles.Author);
    private Task<ApiClient> BobAsync() => fixture.SignInAsync(Unique("bob"), Roles.Approver);

    // Personas are unique per test so tests sharing one container cannot see each other's
    // approval queues.
    private static string Unique(string name) => $"{name}-{Guid.NewGuid():N}"[..20];

    // ---------- 1 ----------

    [Fact]
    public async Task Ac1_registering_a_document_and_a_part_yields_prefixed_ids_and_draft_revision_A()
    {
        var alice = await AliceAsync();

        var document = await alice.PostAsync("/api/items", new { itemType = "Document", title = "Quality Manual" });
        var part = await alice.PostAsync("/api/items", new { itemType = "Part", title = "Bracket Assembly" });

        Assert.Equal(HttpStatusCode.Created, document.StatusCode);
        Assert.Equal(HttpStatusCode.Created, part.StatusCode);

        var register = await alice.GetAsync<List<RegisterRow>>("/api/register");
        var documentRow = register.Single(row => row.ControlledItemId == document.Guid("controlledItemId"));
        var partRow = register.Single(row => row.ControlledItemId == part.Guid("controlledItemId"));

        Assert.StartsWith("DOC-", documentRow.ControlledId, StringComparison.Ordinal);
        Assert.StartsWith("PRT-", partRow.ControlledId, StringComparison.Ordinal);
        Assert.Matches(@"^(DOC|PRT)-\d{6}$", documentRow.ControlledId);
        Assert.Matches(@"^(DOC|PRT)-\d{6}$", partRow.ControlledId);
        Assert.NotEqual(documentRow.ControlledId, partRow.ControlledId);

        foreach (var created in new[] { document, part })
        {
            var detail = await alice.GetAsync<ItemDetail>($"/api/items/{created.Guid("controlledItemId")}");
            var revision = Assert.Single(detail.Revisions);
            Assert.Equal("A", revision.RevisionLabel);
            Assert.Equal("Draft", revision.Status);
            Assert.Equal(alice.UserId, revision.AuthorUserId);
        }
    }

    // ---------- 2 ----------

    [Fact]
    public async Task Ac2_a_revision_is_approved_only_by_a_different_user_holding_Approver()
    {
        var alice = await AliceAsync();
        var bob = await BobAsync();

        var (itemId, revisionId) = await RegisterWithDraftAsync(alice, "Document", "Inspection Procedure");
        await alice.PostAsync($"/api/items/{itemId}/revisions/{revisionId}/submit");

        // An author without the Approver role is stopped by the role gate first.
        var byAuthor = await alice.PostAsync($"/api/items/{itemId}/revisions/{revisionId}/approve");
        Assert.Equal(HttpStatusCode.Forbidden, byAuthor.StatusCode);

        var byApprover = await bob.PostAsync($"/api/items/{itemId}/revisions/{revisionId}/approve");
        Assert.Equal(HttpStatusCode.Created, byApprover.StatusCode);

        var detail = await bob.GetAsync<ItemDetail>($"/api/items/{itemId}");
        var revision = Assert.Single(detail.Revisions);
        Assert.Equal("Approved", revision.Status);
        Assert.Equal(bob.UserId, revision.ApproverUserId);
        Assert.NotEqual(revision.AuthorUserId, revision.ApproverUserId);
    }

    [Fact]
    public async Task Ac2_self_approval_is_rejected_with_422_even_when_the_author_holds_Approver()
    {
        // dave can normally approve — the refusal must be segregation of duties (422), not role (403).
        var dave = await fixture.SignInAsync(Unique("dave"), Roles.Author, Roles.Approver);

        var (itemId, revisionId) = await RegisterWithDraftAsync(dave, "Document", "Calibration Work Instruction");
        await dave.PostAsync($"/api/items/{itemId}/revisions/{revisionId}/submit");

        var selfApproval = await dave.PostAsync($"/api/items/{itemId}/revisions/{revisionId}/approve");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, selfApproval.StatusCode);

        var detail = await dave.GetAsync<ItemDetail>($"/api/items/{itemId}");
        Assert.Equal("UnderReview", Assert.Single(detail.Revisions).Status);
    }

    [Fact]
    public async Task Ac2_a_revision_the_user_authored_never_appears_in_their_approval_queue()
    {
        var dave = await fixture.SignInAsync(Unique("dave"), Roles.Author, Roles.Approver);
        var bob = await BobAsync();

        var (itemId, revisionId) = await RegisterWithDraftAsync(dave, "Part", "Hydraulic Fitting");
        await dave.PostAsync($"/api/items/{itemId}/revisions/{revisionId}/submit");

        var davesQueue = await dave.GetAsync<List<PendingApproval>>("/api/queries/pending-my-approval");
        Assert.DoesNotContain(davesQueue, pending => pending.RevisionId == revisionId);

        var bobsQueue = await bob.GetAsync<List<PendingApproval>>($"/api/queries/pending-my-approval?minEventSequence={dave.LastEventSequence}");
        Assert.Contains(bobsQueue, pending => pending.RevisionId == revisionId);
    }

    // ---------- 3 ----------

    [Fact]
    public async Task Ac3_a_new_revision_copies_the_approved_metadata_and_takes_the_next_label()
    {
        var alice = await AliceAsync();
        var bob = await BobAsync();

        var (itemId, revisionA) = await RegisterWithDraftAsync(alice, "Document", "Supplier Control Procedure", "Initial issue.");
        await alice.UploadAsync($"/api/items/{itemId}/revisions/{revisionA}/attachment", "proc-a.txt", "text/plain", "REV A BODY"u8.ToArray());
        await alice.PostAsync($"/api/items/{itemId}/revisions/{revisionA}/submit");
        await bob.PostAsync($"/api/items/{itemId}/revisions/{revisionA}/approve");

        var created = await alice.PostAsync($"/api/items/{itemId}/revisions", new { });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var detail = await alice.GetAsync<ItemDetail>($"/api/items/{itemId}");
        var revisionB = detail.Revisions.Single(revision => revision.RevisionLabel == "B");

        Assert.Equal("Draft", revisionB.Status);
        Assert.Equal("Supplier Control Procedure", revisionB.Title);
        Assert.Equal("Initial issue.", revisionB.ChangeDescription);
        Assert.Equal(revisionA, revisionB.CopiedFromRevisionId);
        Assert.True(revisionB.HasAttachment);
        Assert.True(revisionB.AttachmentInherited);
    }

    [Fact]
    public async Task Ac3_a_second_open_revision_is_refused_with_409()
    {
        var alice = await AliceAsync();
        var (itemId, _) = await RegisterWithDraftAsync(alice, "Part", "Landing Gear Pin");

        var second = await alice.PostAsync($"/api/items/{itemId}/revisions", new { });

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    // ---------- 4 ----------

    [Fact]
    public async Task Ac4_the_background_processor_obsoletes_the_prior_approved_revision()
    {
        var alice = await AliceAsync();
        var bob = await BobAsync();

        var (itemId, revisionA) = await RegisterWithDraftAsync(alice, "Document", "Nonconformance Procedure");
        await alice.PostAsync($"/api/items/{itemId}/revisions/{revisionA}/submit");
        await bob.PostAsync($"/api/items/{itemId}/revisions/{revisionA}/approve");

        var createdB = await alice.PostAsync($"/api/items/{itemId}/revisions", new { });
        var revisionB = createdB.Guid("revisionId");
        await alice.PostAsync($"/api/items/{itemId}/revisions/{revisionB}/submit");
        var approvedB = await bob.PostAsync($"/api/items/{itemId}/revisions/{revisionB}/approve");

        // Immediately after approval both revisions are Approved, and the item is on the
        // processor's work list — this transient window is intentional (spec §8).
        var work = await bob.GetWithoutBarrierAsync<List<SupersededApprovedRevision>>(
            $"/api/internal/superseded?minEventSequence={approvedB.EventSequence}");
        var pending = Assert.Single(work, entry => entry.ControlledItemId == itemId);
        Assert.Equal(revisionA, pending.SupersededRevisionId);
        Assert.Equal(revisionB, pending.SupersededByRevisionId);

        // Even mid-window the register shows exactly one current revision.
        var duringWindow = await bob.GetWithoutBarrierAsync<ItemDetail>($"/api/items/{itemId}");
        Assert.Equal(revisionB, duringWindow.CurrentApprovedRevisionId);

        await WaitForObsoletionAsync(bob, itemId, revisionA);

        var settled = await bob.GetWithoutBarrierAsync<ItemDetail>($"/api/items/{itemId}");
        Assert.Single(settled.Revisions, revision => revision.Status == "Approved");
        Assert.Equal(revisionB, settled.CurrentApprovedRevisionId);

        var register = await bob.GetWithoutBarrierAsync<List<RegisterRow>>("/api/register");
        Assert.Equal("B", register.Single(row => row.ControlledItemId == itemId).ApprovedRevisionLabel);
    }

    // ---------- 5 ----------

    [Fact]
    public async Task Ac5_obsolete_revisions_remain_retrievable_and_are_never_deleted()
    {
        var alice = await AliceAsync();
        var bob = await BobAsync();

        var (itemId, revisionA) = await RegisterWithDraftAsync(alice, "Document", "Control of Records");
        await alice.PostAsync($"/api/items/{itemId}/revisions/{revisionA}/submit");
        await bob.PostAsync($"/api/items/{itemId}/revisions/{revisionA}/approve");

        var revisionB = (await alice.PostAsync($"/api/items/{itemId}/revisions", new { })).Guid("revisionId");
        await alice.PostAsync($"/api/items/{itemId}/revisions/{revisionB}/submit");
        await bob.PostAsync($"/api/items/{itemId}/revisions/{revisionB}/approve");

        await WaitForObsoletionAsync(bob, itemId, revisionA);

        var detail = await bob.GetWithoutBarrierAsync<ItemDetail>($"/api/items/{itemId}");
        var obsolete = detail.Revisions.Single(revision => revision.RevisionId == revisionA);

        Assert.Equal("Obsolete", obsolete.Status);
        Assert.Equal(revisionB, obsolete.SupersededByRevisionId);
        Assert.NotNull(obsolete.ObsoletedUtc);
        Assert.Equal(alice.UserId, obsolete.AuthorUserId);
        Assert.Equal(bob.UserId, obsolete.ApproverUserId);
        Assert.Equal(2, detail.Revisions.Count);
    }

    // ---------- 6 ----------

    [Fact]
    public async Task Ac6_a_query_given_a_commands_event_sequence_reflects_that_command()
    {
        var alice = await AliceAsync();
        var bob = await BobAsync();

        // Walk the whole lifecycle, asserting after every single command that a query passed the
        // returned sequence already sees its effect (spec §9.1).
        var registered = await alice.PostAsync("/api/items", new { itemType = "Document", title = "Read Your Write" });
        var itemId = registered.Guid("controlledItemId");
        await AssertVisibleAsync(alice, itemId, registered.EventSequence, detail => Assert.Equal("Draft", Assert.Single(detail.Revisions).Status));

        var revisionA = (await alice.GetAsync<ItemDetail>($"/api/items/{itemId}")).Revisions[0].RevisionId;

        var submitted = await alice.PostAsync($"/api/items/{itemId}/revisions/{revisionA}/submit");
        await AssertVisibleAsync(alice, itemId, submitted.EventSequence, detail => Assert.Equal("UnderReview", Assert.Single(detail.Revisions).Status));

        var rejected = await bob.PostAsync($"/api/items/{itemId}/revisions/{revisionA}/reject", new { reason = "Needs a change record." });
        await AssertVisibleAsync(bob, itemId, rejected.EventSequence, detail =>
        {
            var revision = Assert.Single(detail.Revisions);
            Assert.Equal("Draft", revision.Status);
            Assert.Equal("Needs a change record.", revision.RejectionReason);
        });

        var resubmitted = await alice.PostAsync($"/api/items/{itemId}/revisions/{revisionA}/submit");
        await AssertVisibleAsync(alice, itemId, resubmitted.EventSequence, detail => Assert.Equal("UnderReview", Assert.Single(detail.Revisions).Status));

        var approved = await bob.PostAsync($"/api/items/{itemId}/revisions/{revisionA}/approve");
        await AssertVisibleAsync(bob, itemId, approved.EventSequence, detail => Assert.Equal(revisionA, detail.CurrentApprovedRevisionId));
    }

    [Fact]
    public async Task Ac6_an_unreachable_min_event_sequence_times_out_rather_than_hanging()
    {
        var alice = await AliceAsync();

        var response = await alice.GetRawAsync($"/api/register?minEventSequence={long.MaxValue}");

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
    }

    // ---------- 7 ----------

    [Theory]
    [InlineData("GET", "/api/register")]
    [InlineData("GET", "/api/queries/pending-my-approval")]
    [InlineData("GET", "/api/internal/superseded")]
    [InlineData("POST", "/api/items")]
    public async Task Ac7_endpoints_reject_unauthenticated_requests(string method, string url)
    {
        var anonymous = fixture.CreateAnonymousClient();

        using var request = new HttpRequestMessage(new HttpMethod(method), url)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        var response = await anonymous.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Ac7_role_gated_commands_reject_insufficient_roles_with_403()
    {
        var carol = await fixture.SignInAsync(Unique("carol"), Roles.Reviewer);
        var alice = await AliceAsync();

        // Reviewer cannot register or create revisions.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await carol.PostAsync("/api/items", new { itemType = "Document", title = "Not allowed" })).StatusCode);

        var (itemId, revisionId) = await RegisterWithDraftAsync(alice, "Document", "Role Gate Probe");
        Assert.Equal(HttpStatusCode.Forbidden, (await carol.PostAsync($"/api/items/{itemId}/revisions", new { })).StatusCode);

        // Another author cannot submit someone else's draft.
        var mallory = await fixture.SignInAsync(Unique("mallory"), Roles.Author);
        Assert.Equal(HttpStatusCode.Forbidden, (await mallory.PostAsync($"/api/items/{itemId}/revisions/{revisionId}/submit")).StatusCode);

        // Reviewer can reject but not approve.
        await alice.PostAsync($"/api/items/{itemId}/revisions/{revisionId}/submit");
        Assert.Equal(HttpStatusCode.Forbidden, (await carol.PostAsync($"/api/items/{itemId}/revisions/{revisionId}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.Created,
            (await carol.PostAsync($"/api/items/{itemId}/revisions/{revisionId}/reject", new { reason = "Not ready." })).StatusCode);
    }

    // ---------- 8 ----------

    [Fact]
    public async Task Ac8_a_blob_attached_to_a_draft_revision_round_trips_through_item_detail()
    {
        var alice = await AliceAsync();
        var bytes = Encoding.UTF8.GetBytes("AS9100 controlled document body\n" + new string('x', 5000));

        var (itemId, revisionId) = await RegisterWithDraftAsync(alice, "Document", "Attachment Probe");

        var uploaded = await alice.UploadAsync($"/api/items/{itemId}/revisions/{revisionId}/attachment", "manual.txt", "text/plain", bytes);
        Assert.Equal(HttpStatusCode.Created, uploaded.StatusCode);

        var detail = await alice.GetAsync<ItemDetail>($"/api/items/{itemId}");
        var revision = Assert.Single(detail.Revisions);
        Assert.True(revision.HasAttachment);
        Assert.False(revision.AttachmentInherited);
        Assert.Equal("manual.txt", revision.AttachmentFileName);
        Assert.Equal("text/plain", revision.AttachmentContentType);
        Assert.Equal(bytes.Length, revision.AttachmentSizeBytes);

        var download = await alice.GetRawAsync($"/api/items/{itemId}/revisions/{revisionId}/attachment");
        download.EnsureSuccessStatusCode();
        Assert.Equal(bytes, await download.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Ac8_an_attachment_over_the_limit_is_rejected_with_413()
    {
        var alice = await AliceAsync();
        var (itemId, revisionId) = await RegisterWithDraftAsync(alice, "Document", "Oversized Probe");

        var oversized = new byte[AS9100.Api.Slices.AttachRevisionDocument.AttachRevisionDocumentHandler.MaxAttachmentBytes + 1024];

        var uploaded = await alice.UploadAsync($"/api/items/{itemId}/revisions/{revisionId}/attachment", "huge.bin", "application/octet-stream", oversized);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, uploaded.StatusCode);
    }

    [Fact]
    public async Task Ac8_attaching_to_a_non_draft_revision_is_refused_with_409()
    {
        var alice = await AliceAsync();
        var (itemId, revisionId) = await RegisterWithDraftAsync(alice, "Document", "Locked Revision Probe");
        await alice.PostAsync($"/api/items/{itemId}/revisions/{revisionId}/submit");

        var uploaded = await alice.UploadAsync($"/api/items/{itemId}/revisions/{revisionId}/attachment", "late.txt", "text/plain", "too late"u8.ToArray());

        Assert.Equal(HttpStatusCode.Conflict, uploaded.StatusCode);
    }

    // ---------- helpers ----------

    private static async Task<(Guid ItemId, Guid RevisionId)> RegisterWithDraftAsync(
        ApiClient client, string itemType, string title, string? changeDescription = null)
    {
        var registered = await client.PostAsync("/api/items", new { itemType, title, changeDescription });
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);

        var itemId = registered.Guid("controlledItemId");
        var detail = await client.GetAsync<ItemDetail>($"/api/items/{itemId}");
        return (itemId, detail.Revisions[0].RevisionId);
    }

    private static async Task AssertVisibleAsync(ApiClient client, Guid itemId, long? sequence, Action<ItemDetail> assert)
    {
        Assert.NotNull(sequence);
        assert(await client.GetWithoutBarrierAsync<ItemDetail>($"/api/items/{itemId}?minEventSequence={sequence}"));
    }

    /// <summary>
    /// Waits for the background processor's obsoletion to land. Ticks the processor directly as
    /// well as polling, so the test is deterministic rather than dependent on timer alignment.
    /// </summary>
    private async Task WaitForObsoletionAsync(ApiClient client, Guid itemId, Guid revisionId)
    {
        for (var attempt = 0; attempt < 25; attempt++)
        {
            await fixture.Processor.RunOnceAsync(CancellationToken.None);

            var detail = await client.GetWithoutBarrierAsync<ItemDetail>($"/api/items/{itemId}");
            if (detail.Revisions.Single(revision => revision.RevisionId == revisionId).Status == "Obsolete")
                return;

            await Task.Delay(100);
        }

        Assert.Fail($"Revision {revisionId} was not obsoleted by the background processor.");
    }
}

[CollectionDefinition(nameof(ApiCollection))]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>;
