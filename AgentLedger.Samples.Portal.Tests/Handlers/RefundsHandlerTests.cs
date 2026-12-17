using System.Net;
using AgentLedger.Samples.Portal.Tests.Fixtures;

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

    #endregion
}
