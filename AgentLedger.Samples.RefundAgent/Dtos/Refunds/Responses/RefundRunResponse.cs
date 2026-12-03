using AgentLedger.Samples.RefundAgent.Models;

namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;

/// <summary>
/// The state of a refund run and its steps.
/// </summary>
/// <param name="RunId">The id of the run.</param>
/// <param name="Status">The status of the run, for example <c>Running</c>, <c>Waiting</c> or <c>Completed</c>.</param>
/// <param name="Result">The outcome of a completed run.</param>
/// <param name="Error">The error of a run that failed or whose payment outcome is unknown.</param>
/// <param name="WaitUntil">The deadline of the approval a waiting run needs.</param>
/// <param name="Steps">The steps of the run, in their order.</param>
internal sealed record RefundRunResponse(
    Guid RunId,
    string Status,
    RefundResult? Result,
    string? Error,
    DateTimeOffset? WaitUntil,
    IReadOnlyList<RefundStepResponse> Steps);
