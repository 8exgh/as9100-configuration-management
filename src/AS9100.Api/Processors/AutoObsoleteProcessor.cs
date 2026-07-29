using AS9100.Api.Auth;
using AS9100.Api.EventStore;
using AS9100.Api.ReadModel;
using AS9100.Api.Slices.GetItemsWithSupersededApprovedRevision;
using AS9100.Api.Slices.ObsoleteRevision;

namespace AS9100.Api.Processors;

/// <summary>
/// Spec §8: auto-obsolete the prior approved revision once a superseding revision is approved.
///
/// Approval and obsoletion are deliberately decoupled, so this closes the loop:
/// poll the <c>GetItemsWithSupersededApprovedRevision</c> query for work, then issue an
/// <c>ObsoleteRevision</c> command per hit. It calls the query handler in-process — the same
/// function the HTTP endpoint calls — rather than looping back over HTTP; the command → query →
/// background-command cycle is identical, without paying for auth and serialisation.
/// </summary>
public sealed class AutoObsoleteProcessor(
    ReadModelStore readModel,
    CommandExecutor executor,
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

    /// <summary>One tick's work. Exposed so tests can drive it deterministically.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var work = await readModel.ProjectAsync(
            minEventSequence: null,
            GetItemsWithSupersededApprovedRevisionHandler.Project,
            ct);

        var obsoleted = 0;

        foreach (var item in work)
        {
            var result = await executor.ExecuteAsync(
                item.ControlledItemId,
                CurrentUserExtensions.SystemPrincipal,
                state => ObsoleteRevisionHandler.Decide(state, item.SupersededRevisionId, CurrentUserExtensions.SystemPrincipal),
                ct);

            if (result.IsSuccess)
            {
                obsoleted++;
                logger.LogInformation(
                    "Obsoleted revision {SupersededLabel} of {ControlledId}, superseded by {SupersedingLabel} (event {EventSequence}).",
                    item.SupersededRevisionLabel, item.ControlledId, item.SupersededByRevisionLabel, result.EventSequence);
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
