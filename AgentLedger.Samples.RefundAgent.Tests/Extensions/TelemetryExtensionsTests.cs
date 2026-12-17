using AgentLedger.Samples.RefundAgent.Tests.Fixtures;
using Microsoft.AspNetCore.TestHost;
using OpenTelemetry.Trace;

namespace AgentLedger.Samples.RefundAgent.Tests.Extensions;

public sealed class TelemetryExtensionsTests : IAsyncDisposable
{
    private readonly RefundAgentFactory _factory = new();

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync()
    {
        return _factory.DisposeAsync();
    }

    #region AddSampleTelemetry

    // The container is checked every few seconds; as traces, the checks would bury the refunds
    // somebody looks for in the dashboard.
    [Fact]
    public async Task AddSampleTelemetry_GivenAHealthCheckBeforeACall_ShouldRecordOnlyTheCall()
    {
        // Arrange
        using var recorder = new RequestSpanRecorder();
        await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(recorder))));
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Create(TestTokens.Alice));
        client.DefaultRequestHeaders.Add("traceparent", recorder.TraceParent);

        // Act
        (await client.GetAsync("/health", TestToken)).EnsureSuccessStatusCode();
        (await client.GetAsync("/refunds", TestToken)).EnsureSuccessStatusCode();

        // Assert
        (await recorder.ReadPathAsync(TestToken)).ShouldBe("/refunds");
    }

    #endregion
}
