namespace AgentLedger.Samples.FakePayments.Dtos.Charges.Requests;

/// <summary>
/// A charge to make: the order it belongs to and the amount in EUR.
/// </summary>
public sealed record CreateChargeRequest(string OrderId, decimal Amount);
