namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;

/// <summary>
/// A refund that waits for an approval.
/// </summary>
/// <param name="RunId">The id of the run.</param>
/// <param name="Text">The refund request as it was written.</param>
/// <param name="RequestedBy">The name of the caller who asked for the refund.</param>
/// <param name="CreatedAt">The time the request was accepted.</param>
/// <param name="Request">What the approver is asked to approve.</param>
/// <param name="WaitUntil">The deadline of the approval.</param>
internal sealed record ApprovalItemResponse(
    Guid RunId,
    string Text,
    string RequestedBy,
    DateTimeOffset CreatedAt,
    string? Request,
    DateTimeOffset? WaitUntil);
