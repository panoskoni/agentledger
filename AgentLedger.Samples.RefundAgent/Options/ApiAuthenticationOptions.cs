namespace AgentLedger.Samples.RefundAgent.Options;

/// <summary>
/// The identity provider whose access tokens the refund endpoints accept.
/// </summary>
public sealed class ApiAuthenticationOptions
{
    public const string SectionName = "Authentication";

    /// <summary>
    /// The issuer of the access tokens; its signing keys are read from its discovery document.
    /// The public demo server of Duende by default.
    /// </summary>
    public string Authority { get; init; } = "https://demo.duendesoftware.com";

    /// <summary>
    /// The audience every access token must name. <c>api</c> by default.
    /// </summary>
    public string Audience { get; init; } = "api";

    /// <summary>
    /// The clients whose access tokens the refund endpoints accept, by their <c>client_id</c>. The
    /// token of any other client is answered with 403, and the host does not start without one.
    /// </summary>
    // The audience alone lets every client of the identity provider in, and on the public demo server
    // that is anybody. Empty by default, so a host says whom it trusts instead of trusting everybody.
    public string[] AllowedClients { get; init; } = [];
}
