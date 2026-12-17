namespace AgentLedger.Samples.Portal.Constants;

/// <summary>
/// The name of the session cookie of the portal.
/// </summary>
internal static class CookieNames
{
    // The __Host- prefix makes the browser keep the cookie to this host, over HTTPS and on path /
    // only; a browser refuses it over plain HTTP.
    public const string Secure = "__Host-agentledger-portal";
    public const string Plain = "agentledger-portal";
}
