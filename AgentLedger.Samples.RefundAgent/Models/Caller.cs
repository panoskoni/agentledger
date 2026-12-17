using System.Security.Claims;
using AgentLedger.Samples.RefundAgent.Constants;

namespace AgentLedger.Samples.RefundAgent.Models;

/// <summary>
/// Who calls an endpoint: a user, or a machine with a token of its own.
/// </summary>
/// <param name="Id">The <c>sub</c> of a user, or <c>client:</c> and the <c>client_id</c> of a machine caller.</param>
/// <param name="Name">The <c>name</c> of a user, or the id when the token has no name.</param>
/// <param name="IsMachine">Whether the token was issued to a client for itself, with no user behind it.</param>
internal sealed record Caller(string Id, string Name, bool IsMachine)
{
    public const string ClientPrefix = "client:";

    /// <summary>
    /// Reads the caller from the claims of an access token, or returns <c>null</c> when the token
    /// names neither a user nor a client.
    /// </summary>
    // A client credentials token has no sub, or at some providers the client id as its sub, so the
    // client id names the caller in both cases; the prefix keeps a client from ever having the id of
    // a user.
    public static Caller? FromUser(ClaimsPrincipal user)
    {
        var subject = user.FindFirst(ClaimNames.Subject)?.Value;
        var clientId = user.FindFirst(ClaimNames.ClientId)?.Value;
        var name = user.FindFirst(ClaimNames.Name)?.Value;

        if (!string.IsNullOrEmpty(subject) && !string.Equals(subject, clientId, StringComparison.Ordinal))
        {
            return Create(subject, name, isMachine: false);
        }

        return string.IsNullOrEmpty(clientId) ? null : Create(ClientPrefix + clientId, name, isMachine: true);
    }

    private static Caller Create(string id, string? name, bool isMachine)
    {
        return new Caller(id, string.IsNullOrWhiteSpace(name) ? id : name, isMachine);
    }
}
