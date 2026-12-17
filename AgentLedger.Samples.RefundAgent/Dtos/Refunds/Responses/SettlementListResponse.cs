namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;

/// <summary>
/// The refunds whose payment an approver has to settle, newest first.
/// </summary>
internal sealed record SettlementListResponse(IReadOnlyList<SettlementItemResponse> Items);
