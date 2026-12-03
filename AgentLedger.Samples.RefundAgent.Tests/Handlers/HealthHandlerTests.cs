using System.Net;
using System.Net.Http.Json;
using AgentLedger.Samples.RefundAgent.Dtos.Health.Responses;
using AgentLedger.Samples.RefundAgent.Tests.Fixtures;

namespace AgentLedger.Samples.RefundAgent.Tests.Handlers;

public sealed class HealthHandlerTests : IAsyncDisposable
{
    private readonly RefundAgentFactory _factory = new();

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync()
    {
        return _factory.DisposeAsync();
    }

    #region GetHealthAsync

    // Container health checks and the crash demo call it without a token.
    [Fact]
    public async Task GetHealthAsync_GivenNoToken_ShouldReturnOk()
    {
        // Arrange
        var client = _factory.CreateClient(caller: null);

        // Act
        var response = await client.GetAsync("/health", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var health = (await response.Content.ReadFromJsonAsync<HealthResponse>(TestToken)).ShouldNotBeNull();
        health.CheckedAt.ShouldBe(_factory.TimeProvider.GetUtcNow());
    }

    #endregion
}
