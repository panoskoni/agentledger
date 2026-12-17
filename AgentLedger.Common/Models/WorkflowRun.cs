namespace AgentLedger.Common.Models;

/// <summary>
/// One run of a workflow, as the journal keeps it.
/// </summary>
/// <remarks>
/// The properties are set with <c>init</c>, and the ones every run has are required, so a field
/// added later does not break the code that creates runs.
/// </remarks>
public sealed record WorkflowRun
{
    /// <summary>
    /// The run id: a version 7 GUID, so runs sort by creation time, unless the caller chose another
    /// one.
    /// </summary>
    public required Guid RunId { get; init; }

    /// <summary>
    /// The name of the workflow; the run is resumed by this name.
    /// </summary>
    public required string WorkflowName { get; init; }

    /// <summary>
    /// The workflow input as JSON.
    /// </summary>
    public required string InputJson { get; init; }

    /// <summary>
    /// The state of the run.
    /// </summary>
    public required RunStatus Status { get; init; }

    /// <summary>
    /// The workflow output as JSON, once the run completed.
    /// </summary>
    public string? OutputJson { get; init; }

    /// <summary>
    /// The error, once the run failed or its outcome became unknown.
    /// </summary>
    public RecordedError? Error { get; init; }

    /// <summary>
    /// The time the run started.
    /// </summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// The time the run last changed state, or was last claimed by a resumer.
    /// </summary>
    public required DateTimeOffset UpdatedAt { get; init; }

    /// <summary>
    /// The deadline of the approval the run waits for, while its status is
    /// <see cref="RunStatus.Waiting"/>.
    /// </summary>
    public DateTimeOffset? WaitUntil { get; init; }

    /// <summary>
    /// The W3C trace context of the span that created the run, if there was one, so every later
    /// execution of the run links to that trace; it never changes.
    /// </summary>
    public string? TraceParent { get; init; }
}
