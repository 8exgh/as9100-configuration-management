namespace AS9100.Api.EventStore;

/// <summary>Failure kinds a command can produce, mapped to the status codes in spec §7.1.</summary>
public enum CommandErrorKind
{
    /// <summary>400 — malformed/invalid input.</summary>
    BadRequest,

    /// <summary>403 — role not permitted.</summary>
    Forbidden,

    /// <summary>404 — aggregate/revision missing.</summary>
    NotFound,

    /// <summary>409 — invalid state transition / invariant violation / concurrency clash.</summary>
    Conflict,

    /// <summary>413 — attachment exceeds limit.</summary>
    PayloadTooLarge,

    /// <summary>422 — segregation-of-duties violation on approval.</summary>
    SegregationOfDuties,
}

public sealed record CommandError(CommandErrorKind Kind, string Message)
{
    public static CommandError BadRequest(string message) => new(CommandErrorKind.BadRequest, message);
    public static CommandError Forbidden(string message) => new(CommandErrorKind.Forbidden, message);
    public static CommandError NotFound(string message) => new(CommandErrorKind.NotFound, message);
    public static CommandError Conflict(string message) => new(CommandErrorKind.Conflict, message);
    public static CommandError PayloadTooLarge(string message) => new(CommandErrorKind.PayloadTooLarge, message);
    public static CommandError SegregationOfDuties(string message) => new(CommandErrorKind.SegregationOfDuties, message);

    public int StatusCode => Kind switch
    {
        CommandErrorKind.BadRequest => StatusCodes.Status400BadRequest,
        CommandErrorKind.Forbidden => StatusCodes.Status403Forbidden,
        CommandErrorKind.NotFound => StatusCodes.Status404NotFound,
        CommandErrorKind.Conflict => StatusCodes.Status409Conflict,
        CommandErrorKind.PayloadTooLarge => StatusCodes.Status413PayloadTooLarge,
        CommandErrorKind.SegregationOfDuties => StatusCodes.Status422UnprocessableEntity,
        _ => StatusCodes.Status500InternalServerError,
    };
}

/// <summary>Outcome of a command: the global sequence of the last appended event, or a typed error.</summary>
public readonly record struct CommandResult
{
    private CommandResult(long eventSequence, CommandError? error)
    {
        EventSequence = eventSequence;
        Error = error;
    }

    public long EventSequence { get; }
    public CommandError? Error { get; }
    public bool IsSuccess => Error is null;

    public static CommandResult Ok(long eventSequence) => new(eventSequence, null);
    public static CommandResult Fail(CommandError error) => new(0, error);

    /// <summary>201 Created with { eventSequence } on success (spec §7.1), else the mapped error status.</summary>
    public IResult ToHttpResult() =>
        IsSuccess
            ? Results.Json(new { eventSequence = EventSequence }, statusCode: StatusCodes.Status201Created)
            : Results.Problem(title: Error!.Kind.ToString(), detail: Error.Message, statusCode: Error.StatusCode);
}

/// <summary>What a <c>Decide</c> function returns: events to append, or a typed error.</summary>
public readonly record struct Decision
{
    private Decision(IReadOnlyList<PendingEvent>? events, CommandError? error)
    {
        Events = events ?? [];
        Error = error;
    }

    public IReadOnlyList<PendingEvent> Events { get; }
    public CommandError? Error { get; }
    public bool IsSuccess => Error is null;

    public static Decision Emit(params PendingEvent[] events) => new(events, null);
    public static Decision Fail(CommandError error) => new(null, error);
}
