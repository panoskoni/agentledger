using System.Net;
using AgentLedger.Samples.Portal.Extensions;
using AgentLedger.Samples.Portal.Options;
using AgentLedger.Samples.Portal.Tests.Fixtures;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace AgentLedger.Samples.Portal.Tests.Extensions;

public sealed class PortalBffExtensionsTests : IAsyncDisposable
{
    private readonly PortalFactory _factory = new();

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync()
    {
        return _factory.DisposeAsync();
    }

    #region AddPortalBff

    // The code comes back in a plain redirect and is useless without the verifier that only the
    // portal knows; a sign-in without either would break on the Lax cookies or lose that protection.
    [Fact]
    public async Task AddPortalBff_GivenAVisitorWhoSignsIn_ShouldAskTheProviderForACodeWithPkce()
    {
        // Arrange
        var visitor = _factory.CreateVisitor();

        // Act
        var response = await visitor.GetAsync("/bff/login", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = response.Headers.Location.ShouldNotBeNull();
        location.GetLeftPart(UriPartial.Path).ShouldBe($"{StubIdentityProvider.Issuer}/connect/authorize");
        var query = QueryHelpers.ParseQuery(location.Query);
        query["response_type"].ToString().ShouldBe("code");
        query["code_challenge_method"].ToString().ShouldBe("S256");
        query["code_challenge"].ToString().ShouldNotBeEmpty();
        query["scope"].ToString().ShouldBe("openid profile email api");

        // The query is the default of the code flow, so the handler names only another mode, such as
        // form_post, which would come back without the Lax cookies.
        query.ContainsKey("response_mode").ShouldBeFalse();
    }

    // Over HTTPS the browser keeps the cookie to this host only; over HTTP, as on a developer's
    // machine, it would refuse that prefix. Neither lets a script or another site use the cookie.
    [Theory]
    [InlineData(false, "agentledger-portal=")]
    [InlineData(true, "__Host-agentledger-portal=")]
    public async Task AddPortalBff_AfterASignIn_ShouldKeepTheSessionInAnHttpOnlyStrictCookie(bool usesHttps, string expectedStart)
    {
        // Arrange
        await using var factory = new PortalFactory(usesHttps);

        // Act
        var callback = await factory.CompleteSignInAsync(factory.CreateVisitor());

        // Assert
        var cookie = callback.Headers.GetValues("Set-Cookie").Where(value => value.Contains("agentledger-portal", StringComparison.Ordinal)).ShouldHaveSingleItem();
        cookie.ShouldStartWith(expectedStart);
        cookie.ShouldContain("; path=/;");
        cookie.ShouldContain("; samesite=strict");
        cookie.ShouldContain("; httponly");
        cookie.Contains("; secure", StringComparison.Ordinal).ShouldBe(usesHttps);
    }

    // The app learns who signed in, but a token in its hands would be one script away from a thief.
    [Fact]
    public async Task AddPortalBff_AfterASignIn_ShouldTellTheAppWhoSignedInWithoutAToken()
    {
        // Arrange
        var user = await _factory.CreateSignedInUserAsync();

        // Act
        var response = await user.SendAsync(HttpMethod.Get, "/bff/user");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync(TestToken);
        body.ShouldContain(StubIdentityProvider.UserName);
        body.ShouldNotContain(StubIdentityProvider.UserAccessToken);
        body.ShouldNotContain("_token");
    }

    // A user who reopens an old callback, or whose code the provider refuses, lands on the app as
    // signed out instead of on a blank error page.
    [Fact]
    public async Task AddPortalBff_GivenACodeTheProviderRefuses_ShouldReturnToTheAppWithoutASession()
    {
        // Arrange
        _factory.IdentityProvider.RefusesCodes = true;
        var visitor = _factory.CreateVisitor();

        // Act
        var callback = await _factory.CompleteSignInAsync(visitor);

        // Assert
        callback.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        callback.Headers.Location.ShouldBe(new Uri("/", UriKind.Relative));
        (await visitor.SendAsync(HttpMethod.Get, "/bff/user")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // A link on another site must not sign anybody out: the sign-out needs the session id, which only
    // the app knows.
    [Fact]
    public async Task AddPortalBff_GivenASignOutWithoutTheSessionId_ShouldKeepTheSession()
    {
        // Arrange
        var user = await _factory.CreateSignedInUserAsync();

        // Act
        var response = await user.GetAsync("/bff/logout", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await user.SendAsync(HttpMethod.Get, "/bff/user")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // A portal without a client cannot sign anybody in; it says so at the start, not at the first
    // click.
    [Theory]
    [InlineData("", "secret")]
    [InlineData("interactive.confidential", " ")]
    public void AddPortalBff_GivenNoClientIdOrSecret_ShouldThrow(string clientId, string clientSecret)
    {
        // Arrange
        var options = new PortalOptions { ClientId = clientId, ClientSecret = clientSecret };

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => new ServiceCollection().AddPortalBff(options, connectionString: null, usesHttps: false))
            .Message.ShouldContain("Portal:ClientId");
    }

    #endregion
}
