namespace AgentLedger.Common.Models;

/// <summary>
/// One step of a run, as the journal keeps it.
/// </summary>
/// <param name="RunId">The run the step belongs to.</param>
/// <param name="Sequence">The position of the step in the run, starting at 0.</param>
/// <param name="Name">The step name, with <c>#n</c> appended for the n-th repeat of a name.</param>
/// <param name="Status">The state of the step.</param>
/// <param name="ResultJson">The step result as JSON, once the step completed; <c>null</c> for a step without a result.</param>
/// <param name="Error">The error, once the step failed.</param>
/// <param name="StartedAt">The time the step started.</param>
/// <param name="CompletedAt">The time the step completed or failed.</param>
public sealed record StepRecord(
    Guid RunId,
    int Sequence,
    string Name,
    StepStatus Status,
    string? ResultJson,
    RecordedError? Error,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt);
