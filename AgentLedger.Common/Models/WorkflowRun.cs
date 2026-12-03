namespace AgentLedger.Common.Models;

/// <summary>
/// One run of a workflow, as the journal keeps it.
/// </summary>
/// <param name="RunId">The run id; a version 7 GUID, so runs sort by creation time.</param>
/// <param name="WorkflowName">The name of the workflow; the run is resumed by this name.</param>
/// <param name="InputJson">The workflow input as JSON.</param>
/// <param name="Status">The state of the run.</param>
/// <param name="OutputJson">The workflow output as JSON, once the run completed.</param>
/// <param name="Error">The error, once the run failed.</param>
/// <param name="CreatedAt">The time the run started.</param>
/// <param name="UpdatedAt">The time the run last changed state.</param>
public sealed record WorkflowRun(
    Guid RunId,
    string WorkflowName,
    string InputJson,
    RunStatus Status,
    string? OutputJson,
    RecordedError? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
