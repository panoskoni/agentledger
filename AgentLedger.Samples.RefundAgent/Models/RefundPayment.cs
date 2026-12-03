namespace AgentLedger.Samples.RefundAgent.Models;

/// <summary>
/// A refund to pay: the order and the amount in EUR.
/// </summary>
public sealed record RefundPayment(string OrderId, decimal Amount);
