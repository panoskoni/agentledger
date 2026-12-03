using System.Security.Claims;
using AgentLedger.Samples.RefundAgent.Constants;

namespace AgentLedger.Samples.RefundAgent.Extensions;

/// <summary>
/// Reads the scopes of an access token.
/// </summary>
internal static class ClaimsPrincipalExtensions
{
    /// <remarks>
    /// The demo server writes the scopes as a JSON array, which becomes one claim per scope; other
    /// servers write one claim with the scopes separated by spaces, so both forms are read.
    /// </remarks>
    public static bool HasScope(this ClaimsPrincipal user, string scope)
    {
        return user.FindAll(ClaimNames.Scope)
            .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Contains(scope, StringComparer.Ordinal);
    }
}
