namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;

/// <summary>
/// A refund whose payment has an unknown outcome and waits for an approver to settle it.
/// </summary>
/// <param name="RunId">The id of the run.</param>
/// <param name="Text">The refund request as it was written.</param>
/// <param name="RequestedBy">The name of the caller who asked for the refund.</param>
/// <param name="CreatedAt">The time the request was accepted.</param>
/// <param name="ApprovedRequest">What an approver approved before the payment; nothing for a refund below the approval threshold.</param>
/// <param name="IdempotencyKey">The key the payment was sent with, which finds its charge at the payment API.</param>
/// <param name="UnknownSince">The time the agent gave up on the outcome.</param>
// Without the amount as a field of its own: the journal does not keep the input of a tool, and the
// answer of the model is not read here, so the list does not depend on what the workflow journals.
internal sealed record SettlementItemResponse(
    Guid RunId,
    string Text,
    string RequestedBy,
    DateTimeOffset CreatedAt,
    string? ApprovedRequest,
    string IdempotencyKey,
    DateTimeOffset UnknownSince);
