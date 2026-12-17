namespace AgentLedger.Samples.Portal.Dtos.Health.Responses;

/// <summary>
/// The status of the portal host.
/// </summary>
/// <param name="Status">Always <c>Healthy</c> while the host answers.</param>
/// <param name="CheckedAt">The time the check ran.</param>
internal sealed record HealthResponse(string Status, DateTimeOffset CheckedAt);
