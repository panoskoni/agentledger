using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace AgentLedger.Samples.Portal.Tests.Fixtures;

/// <summary>
/// Answers the calls of the portal to its OpenID Connect provider, inside the test process: the
/// exchange of a code for the tokens of Alice, the user info, and the client credentials token.
/// </summary>
internal sealed class StubIdentityProvider : HttpMessageHandler
{
    public const string Issuer = "https://identity.test";
    public const string UserAccessToken = "access-token-of-alice";
    public const string ClientAccessToken = "access-token-of-the-portal";
    public const string Subject = "1";
    public const string UserName = "Alice Smith";

    private const string ClientId = "interactive.confidential";

    // One key for the whole run; generating an RSA key per test would only slow the tests down.
    private static readonly RsaSecurityKey s_signingKey = new(RSA.Create(2048)) { KeyId = "test-key" };
    private static readonly JsonWebTokenHandler s_handler = new();

    private readonly ConcurrentQueue<string> _grantTypes = new();

    /// <summary>
    /// The nonce of the running sign-in, which the identity token has to repeat.
    /// </summary>
    public string? Nonce { get; set; }

    /// <summary>
    /// Whether the provider refuses to exchange a code, like one that was used before.
    /// </summary>
    public bool RefusesCodes { get; set; }

    /// <summary>
    /// The grant type of every token request, oldest first.
    /// </summary>
    public IReadOnlyCollection<string> GrantTypes => [.. _grantTypes];

    /// <summary>
    /// What the discovery document of the provider would say.
    /// </summary>
    public static OpenIdConnectConfiguration CreateConfiguration()
    {
        var configuration = new OpenIdConnectConfiguration
        {
            Issuer = Issuer,
            AuthorizationEndpoint = $"{Issuer}/connect/authorize",
            TokenEndpoint = $"{Issuer}/connect/token",
            UserInfoEndpoint = $"{Issuer}/connect/userinfo",
            EndSessionEndpoint = $"{Issuer}/connect/endsession"
        };
        configuration.SigningKeys.Add(s_signingKey);

        return configuration;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri?.AbsolutePath == "/connect/userinfo")
        {
            return Json(new { sub = Subject, name = UserName });
        }

        var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
        var grantType = form["grant_type"].ToString();
        _grantTypes.Enqueue(grantType);

        if (grantType == "client_credentials")
        {
            return Json(new { access_token = ClientAccessToken, token_type = "Bearer", expires_in = 3600 });
        }

        return RefusesCodes
            ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_grant" }) }
            : Json(new { access_token = UserAccessToken, id_token = CreateIdentityToken(), token_type = "Bearer", expires_in = 3600 });
    }

    private string CreateIdentityToken()
    {
        // The lifetime is checked against the system clock by the token validation.
        var now = DateTime.UtcNow;

        return s_handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = ClientId,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddHours(1),
            Claims = new Dictionary<string, object> { ["sub"] = Subject, ["name"] = UserName, ["sid"] = "session-1", ["nonce"] = Nonce! },
            SigningCredentials = new SigningCredentials(s_signingKey, SecurityAlgorithms.RsaSha256)
        });
    }

    private static HttpResponseMessage Json(object body)
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    }
}
