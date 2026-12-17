namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Requests;

/// <summary>
/// What an approver found at the payment provider about a payment whose outcome stayed unknown: the
/// charge it made, or the reason it made none. The approver is the caller.
/// </summary>
internal sealed record SettlePaymentRequest(bool TookEffect, string? ChargeId = null, string? Reason = null);
