using AS9100.Api.Auth;
using AS9100.Api.EventStore;
using AS9100.Api.Slices.GetItemsWithSupersededApprovedRevision;
using AS9100.Api.Slices.ObsoleteRevision;
using AS9100.Api.Tenancy;

namespace AS9100.Api.Processors;

/// <summary>
/// Spec §8: auto-obsolete the prior approved revision once a superseding revision is approved.
///
/// Approval and obsoletion are deliberately decoupled, so this closes the loop: each tick sweeps
/// every tenant, polls that tenant's <c>GetItemsWithSupersededApprovedRevision</c> query for work,
/// then issues an <c>ObsoleteRevision</c> command per hit. It calls the query handler in-process —
/// the same function the HTTP endpoint calls — rather than looping back over HTTP; the command →
/// query → background-command cycle is identical, without paying for auth and serialisation.
/// </summary>
public sealed class AutoObsoleteProcessor(
    MasterDb master,
    TenantStores tenants,
    ILogger<AutoObsoleteProcessor> logger) : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TickInterval);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // Never let a bad tick kill the timer loop; the next tick retries the same work.
                logger.LogError(exception, "Auto-obsolete tick failed.");
            }
        }
    }

    /// <summary>One tick's work across every tenant. Exposed so tests can drive it deterministically.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var obsoleted = 0;

        foreach (var tenantId in await master.ListTenantIdsAsync(ct))
            obsoleted += await RunOnceForTenantAsync(tenantId, ct);

        return obsoleted;
    }

    private async Task<int> RunOnceForTenantAsync(Guid tenantId, CancellationToken ct)
    {
        var stack = await tenants.StackForAsync(tenantId, ct);

        var work = await stack.ReadModel.ProjectAsync(
            minEventSequence: null,
            GetItemsWithSupersededApprovedRevisionHandler.Project,
            ct);

        var obsoleted = 0;

        foreach (var item in work)
        {
            var result = await stack.Executor.ExecuteAsync(
                item.ControlledItemId,
                CurrentUserExtensions.SystemPrincipal,
                state => ObsoleteRevisionHandler.Decide(state, item.SupersededRevisionId, CurrentUserExtensions.SystemPrincipal),
                ct);

            if (result.IsSuccess)
            {
                obsoleted++;
                logger.LogInformation(
                    "Obsoleted revision {SupersededLabel} of {ControlledId} in tenant {TenantId}, superseded by {SupersedingLabel} (event {EventSequence}).",
                    item.SupersededRevisionLabel, item.ControlledId, tenantId, item.SupersededByRevisionLabel, result.EventSequence);
            }
            else if (result.Error!.Kind == CommandErrorKind.Conflict)
            {
                // Expected: the work list came from a projection that has since moved on, or another
                // tick already handled this revision. Not an error — it drops off the next poll.
                logger.LogDebug(
                    "Skipping obsoletion of {SupersededLabel} on {ControlledId}: {Detail}",
                    item.SupersededRevisionLabel, item.ControlledId, result.Error.Message);
            }
            else
            {
                logger.LogWarning(
                    "Could not obsolete {SupersededLabel} on {ControlledId}: {Kind} — {Detail}",
                    item.SupersededRevisionLabel, item.ControlledId, result.Error.Kind, result.Error.Message);
            }
        }

        return obsoleted;
    }
}
