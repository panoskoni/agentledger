using AgentLedger.Samples.Portal.Constants;
using AgentLedger.Samples.Portal.Options;
using Duende.Bff;
using Duende.Bff.AccessTokenManagement;
using Duende.Bff.Yarp;
using Microsoft.AspNetCore.Routing.Patterns;

namespace AgentLedger.Samples.Portal.Handlers;

/// <summary>
/// Forwards the refund calls of the React app to the refund agent, with an access token that the
/// browser never sees.
/// </summary>
/// <remarks>
/// Every forwarded call needs the anti-forgery header (<c>X-CSRF: 1</c>), which a cross-site form
/// or link cannot send.
/// </remarks>
internal class RefundsHandler(PortalOptions options) : BaseHandler
{
    #region EndpointMapping

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        // The refunds of the signed-in user: the agent sees who calls through the user's token, and
        // a call without a session gets a 401.
        endpoints.MapRemoteBffApiEndpoint(RouteNames.Refunds, RefundAgentUri(RouteNames.RefundAgentRefunds))
            .WithAccessToken(RequiredTokenType.User);

        // The counts of the landing page, for visitors who have not signed in yet: the portal asks
        // with a client credentials token of its own client, which carries no user. Everybody can make
        // this call, so it is the only one: GET on the exact path. The BFF maps a route with everything
        // below it and for every method; what no longer matches gets the 404 of an unknown API path.
        endpoints.MapRemoteBffApiEndpoint(RouteNames.Summary, RefundAgentUri(RouteNames.RefundAgentSummary))
            .WithAccessToken(RequiredTokenType.Client)
            .AllowAnonymous()
            .WithMetadata(new HttpMethodMetadata([HttpMethods.Get]))
            .Add(endpoint => ((RouteEndpointBuilder)endpoint).RoutePattern = RoutePatternFactory.Parse(RouteNames.Summary));
    }

    #endregion

    private Uri RefundAgentUri(string path)
    {
        return new Uri($"{options.RefundAgentUrl.ToString().TrimEnd('/')}/{path}");
    }
}
