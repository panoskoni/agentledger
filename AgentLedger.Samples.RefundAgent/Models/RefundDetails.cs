namespace AgentLedger.Samples.RefundAgent.Models;

/// <summary>
/// What the model read from a refund request: the order, the amount in EUR and the reason.
/// </summary>
public sealed record RefundDetails(string OrderId, decimal Amount, string Reason);
