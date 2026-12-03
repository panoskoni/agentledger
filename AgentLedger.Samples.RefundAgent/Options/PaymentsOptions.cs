namespace AgentLedger.Samples.RefundAgent.Options;

/// <summary>
/// Where the payment API runs.
/// </summary>
public sealed class PaymentsOptions
{
    public const string SectionName = "Payments";

    /// <summary>
    /// The base address of the fake payment API.
    /// </summary>
    public Uri BaseUrl { get; init; } = new("http://localhost:8081");
}
