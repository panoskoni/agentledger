namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Requests;

/// <summary>
/// The decision of an approver on a refund that waits for an approval; the approver is the caller.
/// </summary>
internal sealed record DecideRefundRequest(bool Approved, string? Comment = null);
