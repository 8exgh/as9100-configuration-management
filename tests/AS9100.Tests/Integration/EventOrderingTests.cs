using System.Net;
using AS9100.Api.Auth;
using AS9100.Api.Slices.GetRegister;

namespace AS9100.Tests.Integration;

/// <summary>
/// Guards the property the whole read side depends on: the global event sequence can be polled
/// with a plain "&gt; cursor" without ever skipping an event.
///
/// A bigserial alone does not give this — sequences are assigned at INSERT but become visible at
/// COMMIT, so a late-committing lower sequence would be stepped over and lost forever. The event
/// store serialises appends with an advisory lock to close that hole; if that lock is ever removed,
/// these tests are what fail.
/// </summary>
[Collection(nameof(ApiCollection))]
public class EventOrderingTests(ApiFixture fixture)
{
    [Fact]
    public async Task Concurrent_registrations_produce_unique_controlled_ids_and_no_lost_events()
    {
        const int concurrentRegistrations = 30;
        var client = await fixture.SignInAsync($"loadbot-{Guid.NewGuid():N}"[..20], Roles.Author);

        var before = await client.GetAsync<List<RegisterRow>>("/api/register");
        var existingPartIds = before.Where(row => row.ItemType == "Part").Select(row => row.ControlledId).ToHashSet();

        var responses = await Task.WhenAll(Enumerable.Range(0, concurrentRegistrations).Select(index =>
            client.PostAsync("/api/items", new { itemType = "Part", title = $"Concurrent Part {index}" })));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));

        var highestSequence = responses.Max(response => response.EventSequence!.Value);
        var after = await client.GetWithoutBarrierAsync<List<RegisterRow>>($"/api/register?minEventSequence={highestSequence}");

        // Every registration is visible to the read model — nothing was skipped by the poller.
        var registeredIds = responses.Select(response => response.Guid("controlledItemId")).ToHashSet();
        Assert.All(registeredIds, id => Assert.Contains(after, row => row.ControlledItemId == id));

        // Every controlled ID is unique, and the new ones form a contiguous block.
        var newPartIds = after
            .Where(row => row.ItemType == "Part" && !existingPartIds.Contains(row.ControlledId))
            .Select(row => int.Parse(row.ControlledId["PRT-".Length..]))
            .OrderBy(number => number)
            .ToList();

        Assert.Equal(concurrentRegistrations, newPartIds.Count);
        Assert.Equal(newPartIds.Count, newPartIds.Distinct().Count());
        Assert.Equal(Enumerable.Range(newPartIds[0], concurrentRegistrations), newPartIds);
    }

    [Fact]
    public async Task Concurrent_commands_on_one_item_are_serialised_by_optimistic_concurrency()
    {
        var alice = await fixture.SignInAsync($"racer-{Guid.NewGuid():N}"[..20], Roles.Author);

        var registered = await alice.PostAsync("/api/items", new { itemType = "Document", title = "Race Probe" });
        var itemId = registered.Guid("controlledItemId");
        var revisionId = (await alice.GetAsync<AS9100.Api.Slices.GetItemDetail.ItemDetail>($"/api/items/{itemId}")).Revisions[0].RevisionId;

        // Fire the same submit ten times at once: exactly one may win. The rest lose on either the
        // stream version (concurrency) or the state check (already UnderReview) — both are 409.
        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            alice.PostAsync($"/api/items/{itemId}/revisions/{revisionId}/submit")));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.All(
            responses.Where(response => response.StatusCode != HttpStatusCode.Created),
            response => Assert.Equal(HttpStatusCode.Conflict, response.StatusCode));

        var detail = await alice.GetWithoutBarrierAsync<AS9100.Api.Slices.GetItemDetail.ItemDetail>($"/api/items/{itemId}");
        Assert.Equal("UnderReview", Assert.Single(detail.Revisions).Status);
    }
}
