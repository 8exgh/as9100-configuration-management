using AS9100.Api.Auth;
using AS9100.Api.Domain;

namespace AS9100.Api.EventStore;

/// <summary>
/// The command pipeline of spec §2.2, in one place:
/// load the entire aggregate stream → rehydrate → validate → append → return the last global
/// event sequence. Every stream-bound command slice runs through here, so none of them repeat
/// concurrency handling or status mapping.
/// </summary>
public sealed class CommandExecutor(PostgresEventStore store)
{
    /// <param name="decide">
    /// Pure validation over the rehydrated state. Runs <em>before</em> the append transaction, so a
    /// rejected command never takes the global append lock.
    /// </param>
    public async Task<CommandResult> ExecuteAsync(
        Guid streamId,
        ICurrentUser user,
        Func<ControlledItemState, Decision> decide,
        CancellationToken ct = default)
    {
        var stream = await store.ReadStreamAsync(streamId, ct);
        var state = ControlledItemState.Rehydrate(stream);

        var decision = decide(state);
        if (!decision.IsSuccess)
            return CommandResult.Fail(decision.Error!);

        try
        {
            var sequence = await store.AppendAsync(
                streamId,
                state.StreamVersion,
                user.UserId,
                (_, _) => Task.FromResult(decision.Events),
                ct);

            return CommandResult.Ok(sequence);
        }
        catch (ConcurrencyException exception)
        {
            // Someone else appended between our read and our append (spec §7.2).
            return CommandResult.Fail(CommandError.Conflict(exception.Message));
        }
    }
}
