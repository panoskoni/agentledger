using System.Net;
using AgentLedger.Samples.Portal.Tests.Fixtures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AgentLedger.Samples.Portal.Tests.Handlers;

public sealed class RefundsHandlerTests : IAsyncDisposable
{
    private const string UserAuthorization = $"Bearer {StubIdentityProvider.UserAccessToken}";
    private const string ClientAuthorization = $"Bearer {StubIdentityProvider.ClientAccessToken}";

    private readonly PortalFactory _factory = new();

    public ValueTask DisposeAsync()
    {
        return _factory.DisposeAsync();
    }

    #region Refunds

    // The refund agent decides who sees what from the token, so the user's own must arrive there. The
    // session cookie is worth as much as the token and stays with the portal.
    [Theory]
    [InlineData("GET", "/api/refunds?limit=5", "/refunds?limit=5")]
    [InlineData("GET", "/api/refunds/me", "/refunds/me")]
    [InlineData("POST", "/api/refunds", "/refunds")]
    public async Task Refunds_GivenASignedInUser_ShouldForwardWithTheUsersTokenAndWithoutTheCookie(string method, string path, string forwardedPath)
    {
        // Arrange
        var user = await _factory.CreateSignedInUserAsync();

        // Act
        var response = await user.SendAsync(new HttpMethod(method), path);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        _factory.RefundAgent.Calls.ShouldBe([new ForwardedCall(method, forwardedPath, UserAuthorization, HasCookie: false)]);
    }

    // Without a session there is no user to ask for; the call must not go on with another token.
    [Fact]
    public async Task Refunds_GivenNoSession_ShouldReturnUnauthorizedAndForwardNothing()
    {
        // Arrange
        var visitor = _factory.CreateVisitor();

        // Act
        var response = await visitor.SendAsync(HttpMethod.Get, "/api/refunds");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        _factory.RefundAgent.Calls.ShouldBeEmpty();
    }

    // A page of another site can make the browser of a signed-in approver send a form, but it cannot
    // add the header, so nothing it sends may reach the refund agent.
    [Theory]
    [InlineData("GET", "/api/refunds")]
    [InlineData("POST", "/api/refunds")]
    [InlineData("GET", "/api/summary")]
    public async Task Refunds_GivenNoAntiForgeryHeader_ShouldReturnUnauthorizedAndForwardNothing(string method, string path)
    {
        // Arrange
        var user = await _factory.CreateSignedInUserAsync();

        // Act
        var response = await user.SendAsync(new HttpMethod(method), path, withAntiForgeryHeader: false);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        _factory.RefundAgent.Calls.ShouldBeEmpty();
    }

    #endregion

    #region Summary

    // The landing page shows the counts before anybody signed in, with a token that carries no user.
    [Fact]
    public async Task Summary_GivenAVisitor_ShouldForwardWithTheTokenOfThePortal()
    {
        // Arrange
        var visitor = _factory.CreateVisitor();

        // Act
        var response = await visitor.SendAsync(HttpMethod.Get, "/api/summary");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        _factory.RefundAgent.Calls.ShouldBe([new ForwardedCall("GET", "/refunds/summary", ClientAuthorization, HasCookie: false)]);
        _factory.IdentityProvider.GrantTypes.ShouldBe(["client_credentials"]);
    }

    // Signed in or not, the counts are the same; the token of the user has no business there.
    [Fact]
    public async Task Summary_GivenASignedInUser_ShouldStillForwardWithTheTokenOfThePortal()
    {
        // Arrange
        var user = await _factory.CreateSignedInUserAsync();

        // Act
        await user.SendAsync(HttpMethod.Get, "/api/summary");

        // Assert
        _factory.RefundAgent.Calls.ShouldHaveSingleItem().Authorization.ShouldBe(ClientAuthorization);
    }

    // The route is open to everybody and carries a token, so it forwards one call and nothing else. A
    // write, or a path below the summary that the refund agent gains one day, would be open as well.
    [Theory]
    [InlineData("POST", "/api/summary")]
    [InlineData("PUT", "/api/summary")]
    [InlineData("DELETE", "/api/summary")]
    [InlineData("HEAD", "/api/summary")]
    [InlineData("GET", "/api/summary/details")]
    [InlineData("GET", "/api/summary//details")]
    [InlineData("GET", "/api/summary/..%2Fme")]
    [InlineData("POST", "/api/summary/details")]
    public async Task Summary_GivenAnotherMethodOrAPathBelow_ShouldReturnNotFoundAndForwardNothing(string method, string path)
    {
        // Arrange
        var visitor = _factory.CreateVisitor();

        // Act
        var response = await visitor.SendAsync(new HttpMethod(method), path);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        _factory.RefundAgent.Calls.ShouldBeEmpty();
        _factory.IdentityProvider.GrantTypes.ShouldBeEmpty();
    }

    #endregion

    #region MapEndpoints

    // Asks every API route the host maps, so a route added later without a sign-in fails here until
    // somebody decides that it may be open.
    [Fact]
    public async Task MapEndpoints_GivenAVisitor_ShouldForwardOnlyTheSummary()
    {
        // Arrange
        var visitor = _factory.CreateVisitor();
        var paths = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Select(endpoint => $"/{endpoint.RoutePattern.RawText?.TrimStart('/')}")
            .Where(pattern => pattern.StartsWith("/api/", StringComparison.Ordinal))
            .Select(pattern => pattern.Split("/{")[0])
            .Distinct()
            .ToList();

        // Act
        foreach (var path in paths)
        {
            await visitor.SendAsync(HttpMethod.Get, path);
        }

        // Assert
        paths.ShouldContain("/api/refunds");
        _factory.RefundAgent.Calls.ShouldHaveSingleItem().PathAndQuery.ShouldBe("/refunds/summary");
    }

    #endregion
}
