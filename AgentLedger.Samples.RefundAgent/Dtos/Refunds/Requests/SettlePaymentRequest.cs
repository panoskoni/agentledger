namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Requests;

/// <summary>
/// What a person found at the payment provider about a payment whose outcome stayed unknown: the
/// charge it made, or the reason it made none.
/// </summary>
internal sealed record SettlePaymentRequest(bool TookEffect, string SettledBy, string? ChargeId, string? Reason);
