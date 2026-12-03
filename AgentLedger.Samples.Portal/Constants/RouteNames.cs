namespace AgentLedger.Samples.Portal.Constants;

/// <summary>
/// The routes of the portal and the routes of the refund agent it forwards to.
/// </summary>
internal static class RouteNames
{
    public const string Health = "/health";
    public const string Refunds = "/api/refunds";
    public const string Summary = "/api/summary";
    public const string IndexFile = "index.html";

    public const string ApiFallback = "/api/{**path}";
    public const string BffFallback = "/bff/{**path}";

    public const string RefundAgentRefunds = "refunds";
    public const string RefundAgentSummary = "refunds/summary";
}
