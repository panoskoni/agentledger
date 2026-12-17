using AgentLedger.Common.Models;

namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;

/// <summary>
/// One step of a refund run, as the journal holds it.
/// </summary>
/// <param name="Sequence">The position of the step in the run, starting at 0.</param>
/// <param name="Name">The name of the step.</param>
/// <param name="Status">The status of the step, for example <c>Completed</c> or <c>Waiting</c>.</param>
/// <param name="Request">What an approval step asks a person to approve.</param>
/// <param name="WaitUntil">The deadline of an approval step.</param>
/// <param name="StartedAt">The time the step started.</param>
/// <param name="CompletedAt">The time the step completed, failed or got its outcome.</param>
internal sealed record RefundStepResponse(
    int Sequence,
    string Name,
    StepStatus Status,
    string? Request,
    DateTimeOffset? WaitUntil,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt);
