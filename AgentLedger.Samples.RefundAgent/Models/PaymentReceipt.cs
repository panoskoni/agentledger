namespace AgentLedger.Samples.RefundAgent.Models;

/// <summary>
/// A charge the payment API recorded, with the idempotency key it was made with, which names the
/// run and the step that made it.
/// </summary>
public sealed record PaymentReceipt(string ChargeId, string OrderId, decimal Amount, string? IdempotencyKey = null);
