namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;

/// <summary>
/// The refunds that wait for an approval, newest first.
/// </summary>
internal sealed record ApprovalListResponse(IReadOnlyList<ApprovalItemResponse> Items);
