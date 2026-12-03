namespace AgentLedger.Samples.FakePayments.Dtos.Charges.Responses;

/// <summary>
/// One charge the fake payment API recorded.
/// </summary>
public sealed record ChargeResponse(string ChargeId, string OrderId, decimal Amount, string IdempotencyKey, DateTimeOffset ChargedAt);
