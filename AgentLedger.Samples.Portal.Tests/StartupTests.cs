using System.Net;
using AgentLedger.Samples.Portal.Tests.Fixtures;

namespace AgentLedger.Samples.Portal.Tests;

public sealed class StartupTests : IAsyncDisposable
{
    private readonly PortalFactory _factory = new();

    public ValueTask DisposeAsync()
    {
        return _factory.DisposeAsync();
    }

    #region ConfigureAsync

    // The fallback of the app answers every unknown path with the page; for a path of the API that
    // would be a 200 with HTML, which the app would try to read as JSON.
    [Theory]
    [InlineData("/api")]
    [InlineData("/api/unknown")]
    [InlineData("/api/refundsx")]
    [InlineData("/bff")]
    [InlineData("/bff/unknown")]
    [InlineData("/bff/diagnostics")]
    public async Task ConfigureAsync_GivenAnUnknownPathOfTheApiOrTheBff_ShouldReturnNotFoundWithoutThePage(string path)
    {
        // Arrange
        var user = await _factory.CreateSignedInUserAsync();

        // Act
        var response = await user.SendAsync(HttpMethod.Get, path);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldNotContain(PortalFactory.PageTitle);
        _factory.RefundAgent.Calls.ShouldBeEmpty();
    }

    // The app routes in the browser, so a reload or a shared link of one of its pages gets the app.
    [Theory]
    [InlineData("/")]
    [InlineData("/approvals")]
    [InlineData("/refunds/0193a5f0-0000-7000-8000-000000000001")]
    public async Task ConfigureAsync_GivenAPageOfTheApp_ShouldReturnThePageWithoutASession(string path)
    {
        // Arrange
        var visitor = _factory.CreateVisitor();

        // Act
        var response = await visitor.SendAsync(HttpMethod.Get, path, withAntiForgeryHeader: false);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("text/html");
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain(PortalFactory.PageTitle);
    }

    #endregion
}
