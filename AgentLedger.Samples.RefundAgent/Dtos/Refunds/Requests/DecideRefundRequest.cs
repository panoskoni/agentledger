namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Requests;

/// <summary>
/// The decision of a person on a refund that waits for an approval.
/// </summary>
internal sealed record DecideRefundRequest(bool Approved, string DecidedBy, string? Comment);
