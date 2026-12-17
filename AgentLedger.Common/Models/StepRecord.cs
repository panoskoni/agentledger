namespace AgentLedger.Common.Models;

/// <summary>
/// One step of a run, as the journal keeps it.
/// </summary>
/// <remarks>
/// The properties are set with <c>init</c>, and the ones every step has are required, so a field
/// added later does not break the code that creates steps.
/// </remarks>
public sealed record StepRecord
{
    /// <summary>
    /// The run the step belongs to.
    /// </summary>
    public required Guid RunId { get; init; }

    /// <summary>
    /// The position of the step in the run, starting at 0.
    /// </summary>
    public required int Sequence { get; init; }

    /// <summary>
    /// The step name, with <c>#n</c> appended for the n-th repeat of a name.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// The state of the step.
    /// </summary>
    public required StepStatus Status { get; init; }

    /// <summary>
    /// The step result as JSON, once the step completed; <c>null</c> in every other state. A
    /// step without a result completes with the JSON text <c>null</c>, so a completed step always has a
    /// value.
    /// </summary>
    public string? ResultJson { get; init; }

    /// <summary>
    /// The error, once the step failed or its outcome became unknown.
    /// </summary>
    public RecordedError? Error { get; init; }

    /// <summary>
    /// The time the step started.
    /// </summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>
    /// The time the step completed, failed or got its outcome.
    /// </summary>
    public DateTimeOffset? CompletedAt { get; init; }

    /// <summary>
    /// The deadline of an approval, for a step that waits or waited for one.
    /// </summary>
    public DateTimeOffset? WaitUntil { get; init; }

    /// <summary>
    /// What a person is asked to approve, for an approval step; it stays after the decision, so
    /// the journal shows what was approved next to the decision in <see cref="ResultJson"/>.
    /// </summary>
    public string? Request { get; init; }

    /// <summary>
    /// The name of the output type, with its namespace and type arguments but no assembly versions,
    /// for a call of a tool that is not safe to retry, so a settlement of its outcome can be checked
    /// against the type the workflow reads back.
    /// </summary>
    public string? OutputType { get; init; }
}
