namespace AgentLedger.Samples.RefundAgent.Constants;

/// <summary>
/// The authorization policies of the endpoints.
/// </summary>
internal static class PolicyNames
{
    /// <summary>
    /// A valid access token with the scope <c>api</c>, issued to a client of
    /// <c>Authentication:AllowedClients</c>; every refund endpoint needs it.
    /// </summary>
    public const string RefundsApi = "refunds-api";

    /// <summary>
    /// A user named in <c>Refunds:Approvers</c>.
    /// </summary>
    public const string Approver = "approver";
}
