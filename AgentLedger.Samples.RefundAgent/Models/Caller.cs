using System.Security.Claims;
using AgentLedger.Samples.RefundAgent.Constants;

namespace AgentLedger.Samples.RefundAgent.Models;

/// <summary>
/// Who calls an endpoint: a user, or a machine with a token of its own.
/// </summary>
/// <param name="Id">The <c>sub</c> of a user, or <c>client:</c> and the <c>client_id</c> of a machine caller.</param>
/// <param name="Name">The <c>name</c> of a user, or the id when the token has no name.</param>
internal sealed record Caller(string Id, string Name)
{
    public const string ClientPrefix = "client:";

    /// <summary>
    /// Reads the caller from the claims of an access token, or returns <c>null</c> when the token
    /// names neither a user nor a client.
    /// </summary>
    // A client credentials token has no sub, so the client id stands in for it; the prefix keeps a
    // client from ever having the id of a user.
    public static Caller? FromUser(ClaimsPrincipal user)
    {
        var id = user.FindFirst(ClaimNames.Subject)?.Value is { Length: > 0 } subject ? subject
            : user.FindFirst(ClaimNames.ClientId)?.Value is { Length: > 0 } clientId ? ClientPrefix + clientId
            : null;
        if (id is null)
        {
            return null;
        }

        var name = user.FindFirst(ClaimNames.Name)?.Value;

        return new Caller(id, string.IsNullOrWhiteSpace(name) ? id : name);
    }
}
