namespace AgentLedger.Samples.FakePayments.Dtos.Charges.Responses;

/// <summary>
/// One charge the fake payment API recorded.
/// </summary>
internal sealed record ChargeResponse(string ChargeId, string OrderId, decimal Amount, string IdempotencyKey, DateTimeOffset ChargedAt);
