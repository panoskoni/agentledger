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
}
