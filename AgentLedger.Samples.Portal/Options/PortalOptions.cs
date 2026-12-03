namespace AgentLedger.Samples.Portal.Options;

/// <summary>
/// Where the refund agent runs, and how the portal signs users in.
/// </summary>
public sealed class PortalOptions
{
    public const string SectionName = "Portal";

    /// <summary>
    /// The base address of the refund agent API. <c>http://localhost:8080</c> by default.
    /// </summary>
    public Uri RefundAgentUrl { get; init; } = new("http://localhost:8080");

    /// <summary>
    /// The OpenID Connect provider. <c>https://demo.duendesoftware.com</c> by default.
    /// </summary>
    public Uri Authority { get; init; } = new("https://demo.duendesoftware.com");

    /// <summary>
    /// The client of the portal at the provider; it signs users in and asks for client tokens.
    /// </summary>
    public string ClientId { get; init; } = string.Empty;

    /// <summary>
    /// The secret of the client.
    /// </summary>
    public string ClientSecret { get; init; } = string.Empty;

    /// <summary>
    /// The scopes of a sign-in, separated by spaces. <c>openid profile email api</c> by default.
    /// </summary>
    public string Scopes { get; init; } = "openid profile email api";
}
