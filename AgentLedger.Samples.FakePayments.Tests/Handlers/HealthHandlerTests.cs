using System.Net;
using AgentLedger.Samples.FakePayments.Dtos.Health.Responses;
using AgentLedger.Samples.FakePayments.Tests.Fixtures;

namespace AgentLedger.Samples.FakePayments.Tests.Handlers;

public sealed class HealthHandlerTests : IAsyncDisposable
{
    private readonly FakePaymentsFactory _factory = new(lateAnswerProbability: 0);

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync()
    {
        return _factory.DisposeAsync();
    }

    #region GetHealthAsync

    // The crash demo reads the status, and the container health check the status code.
    [Fact]
    public async Task GetHealthAsync_ShouldReturnTheStatusAndTheTimeOfTheCheck()
    {
        // Arrange
        var client = _factory.CreateClient();

        // Act
        var response = await client.GetAsync("/health", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var health = await response.Content.ReadFromJsonAsync<HealthResponse>(TestToken);
        health.ShouldBe(new HealthResponse("Healthy", _factory.TimeProvider.GetUtcNow()));
    }

    #endregion
}
