using System.Net;
using AgentLedger.Samples.Portal.Tests.Fixtures;

namespace AgentLedger.Samples.Portal.Tests.Extensions;

public sealed class SecurityHeadersExtensionsTests : IAsyncDisposable
{
    private readonly PortalFactory _factory = new();

    public ValueTask DisposeAsync()
    {
        return _factory.DisposeAsync();
    }

    #region UseSecurityHeaders

    // One answer without the headers is enough for a hostile page to frame it, so every way an answer
    // leaves the portal is covered: the page, a deep link, an error, the BFF itself, a redirect to
    // the provider and the callback that the pre-processing answers.
    [Theory]
    [InlineData("/", HttpStatusCode.OK)]
    [InlineData("/refunds/0193a5f0-0000-7000-8000-000000000001", HttpStatusCode.OK)]
    [InlineData("/health", HttpStatusCode.OK)]
    [InlineData("/api/unknown", HttpStatusCode.NotFound)]
    [InlineData("/api/refunds", HttpStatusCode.Unauthorized)]
    [InlineData("/bff/login", HttpStatusCode.Redirect)]
    [InlineData("/signin-oidc", HttpStatusCode.Redirect)]
    public async Task UseSecurityHeaders_GivenAnyAnswerOfThePortal_ShouldSetTheHeaders(string path, HttpStatusCode expectedStatus)
    {
        // Arrange
        var visitor = _factory.CreateVisitor();

        // Act
        var response = await visitor.SendAsync(HttpMethod.Get, path);

        // Assert
        response.StatusCode.ShouldBe(expectedStatus);
        ShouldCarryTheSecurityHeaders(response);
    }

    // The stubbed refund agent answers with headers that allow framing and scripts from anywhere; a
    // forwarded copy next to the portal's own would confuse the browser, so it is replaced.
    [Fact]
    public async Task UseSecurityHeaders_GivenAForwardedAnswerWithHeadersOfItsOwn_ShouldReplaceThem()
    {
        // Arrange
        var user = await _factory.CreateSignedInUserAsync();

        // Act
        var response = await user.SendAsync(HttpMethod.Get, "/api/refunds");

        // Assert
        _factory.RefundAgent.Calls.Count.ShouldBe(1);
        ShouldCarryTheSecurityHeaders(response);
    }

    #endregion

    private static void ShouldCarryTheSecurityHeaders(HttpResponseMessage response)
    {
        var policy = response.Headers.GetValues("Content-Security-Policy").ShouldHaveSingleItem();
        policy.ShouldContain("default-src 'self'");
        policy.ShouldContain("script-src 'self';");
        policy.ShouldContain("frame-ancestors 'none'");
        response.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
        response.Headers.GetValues("X-Frame-Options").ShouldBe(["DENY"]);
        response.Headers.GetValues("Referrer-Policy").ShouldBe(["no-referrer"]);
    }
}
