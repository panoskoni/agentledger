namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Requests;

/// <summary>
/// What an approver found at the payment provider about a payment whose outcome stayed unknown: the
/// charge it made, or how they know that it made none. The approver is the caller.
/// </summary>
/// <param name="TookEffect">Whether the payment was made.</param>
/// <param name="ChargeId">The charge of a payment that was made; required for one.</param>
/// <param name="Reason">How the approver knows that no payment was made; required for that answer.</param>
internal sealed record SettlePaymentRequest(bool TookEffect, string? ChargeId = null, string? Reason = null);
