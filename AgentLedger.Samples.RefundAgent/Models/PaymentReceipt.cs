namespace AgentLedger.Samples.RefundAgent.Models;

/// <summary>
/// A charge the payment API recorded.
/// </summary>
public sealed record PaymentReceipt(string ChargeId, string OrderId, decimal Amount);
