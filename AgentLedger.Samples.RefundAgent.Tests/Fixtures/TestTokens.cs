using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace AgentLedger.Samples.RefundAgent.Tests.Fixtures;

/// <summary>
/// Issues access tokens the way the demo identity server does, signed with a key of the tests, so
/// no test reaches the network.
/// </summary>
internal static class TestTokens
{
    public const string Issuer = "https://demo.duendesoftware.com";
    public const string Audience = "api";
    public const string AccessTokenType = "at+jwt";

    public static readonly TestCaller Alice = TestCaller.User("1", "Alice Smith");
    public static readonly TestCaller Bob = TestCaller.User("2", "Bob Smith");
    public static readonly TestCaller Carol = TestCaller.User("3", "Carol Smith");
    public static readonly TestCaller Machine = TestCaller.Client("refund-importer");

    // One key for the whole run; generating an RSA key per test would only slow the tests down.
    public static readonly RsaSecurityKey SigningKey = new(RSA.Create(2048)) { KeyId = "test-key" };

    private static readonly JsonWebTokenHandler s_handler = new();

    /// <summary>
    /// Creates a signed access token for a caller.
    /// </summary>
    /// <param name="caller">The caller the token names.</param>
    /// <param name="scopes">The scopes of the token; <c>api</c> and <c>openid</c> by default.</param>
    /// <param name="tokenType">The type in the header; an identity token has <c>JWT</c>.</param>
    /// <param name="audience">The audience of the token.</param>
    public static string Create(TestCaller caller, string[]? scopes = null, string tokenType = AccessTokenType, string audience = Audience)
    {
        Dictionary<string, object> claims = new() { ["scope"] = scopes ?? ["api", "openid"] };
        if (caller.Subject is not null)
        {
            claims["sub"] = caller.Subject;
            claims["name"] = caller.Name;
        }

        if (caller.ClientId is not null)
        {
            claims["client_id"] = caller.ClientId;
        }

        // The lifetime is checked against the system clock by the token validation, not against the
        // fake clock of the host.
        var now = DateTime.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            TokenType = tokenType,
            Claims = claims,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddHours(1),
            SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.RsaSha256)
        };

        return s_handler.CreateToken(descriptor);
    }
}

/// <summary>
/// A user with a subject and a name, or a machine with a client id only.
/// </summary>
internal sealed record TestCaller(string? Subject, string Name, string? ClientId)
{
    public static TestCaller User(string subject, string name)
    {
        return new TestCaller(subject, name, ClientId: "interactive.confidential");
    }

    public static TestCaller Client(string clientId)
    {
        return new TestCaller(Subject: null, $"client:{clientId}", clientId);
    }

    /// <summary>
    /// The caller id the API gives this caller.
    /// </summary>
    public string Id => Subject ?? Name;
}
