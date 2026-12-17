using System.Net;
using AgentLedger.Samples.Portal.Dtos.Health.Responses;
using AgentLedger.Samples.Portal.Tests.Fixtures;

namespace AgentLedger.Samples.Portal.Tests.Handlers;

public sealed class HealthHandlerTests : IAsyncDisposable
{
    private readonly PortalFactory _factory = new();

    public ValueTask DisposeAsync()
    {
        return _factory.DisposeAsync();
    }

    #region GetHealthAsync

    // The container health check has neither a session nor the anti-forgery header.
    [Fact]
    public async Task GetHealthAsync_GivenNeitherASessionNorTheAntiForgeryHeader_ShouldReturnOk()
    {
        // Arrange
        var visitor = _factory.CreateVisitor();

        // Act
        var response = await visitor.SendAsync(HttpMethod.Get, "/health", withAntiForgeryHeader: false);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<HealthResponse>(TestContext.Current.CancellationToken)).ShouldNotBeNull().Status.ShouldBe("Healthy");
    }

    #endregion
}
