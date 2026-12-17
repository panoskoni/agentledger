namespace AgentLedger.Samples.FakePayments.Dtos.Health.Responses;

/// <summary>
/// The status of the fake payment API.
/// </summary>
/// <param name="Status">Always <c>Healthy</c> while the API answers.</param>
/// <param name="CheckedAt">The time the check ran.</param>
internal sealed record HealthResponse(string Status, DateTimeOffset CheckedAt);
