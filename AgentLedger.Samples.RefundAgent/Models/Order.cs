namespace AgentLedger.Samples.RefundAgent.Models;

/// <summary>
/// An order of the shop.
/// </summary>
public sealed record Order(string OrderId, string CustomerId, decimal Total);
