namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;

/// <summary>
/// The refunds of the caller, newest first.
/// </summary>
internal sealed record RefundListResponse(IReadOnlyList<RefundListItemResponse> Items);
