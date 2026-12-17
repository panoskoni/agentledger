using System.Net;
using System.Net.Sockets;
using AgentLedger.Samples.RefundAgent.Services;
using AgentLedger.Samples.RefundAgent.Tests.Fixtures;

namespace AgentLedger.Samples.RefundAgent.Tests.Services;

public sealed class HealthProbeTests : IAsyncDisposable
{
    private readonly RefundAgentFactory _factory = new();

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync()
    {
        return _factory.DisposeAsync();
    }

    #region RunAsync

    // The services that depend on this one start only after this check passed, so it must find the
    // real host on its real route, on a port other than the default too.
    [Fact]
    public async Task RunAsync_GivenARunningHost_ShouldReturnZero()
    {
        // Arrange
        _factory.UseKestrel(port: 0);
        _factory.StartServer();

        // Act
        var exitCode = await HealthProbe.RunAsync($"{_factory.ClientOptions.BaseAddress.Port};9", TestToken);

        // Assert
        exitCode.ShouldBe(0);
    }

    // A host that is still starting or has crashed refuses the connection; the check must fail
    // with its exit code, the only thing Docker reads.
    [Fact]
    public async Task RunAsync_GivenNobodyWhoListens_ShouldReturnOne()
    {
        // Arrange
        var port = GetUnusedPort();

        // Act
        var exitCode = await HealthProbe.RunAsync($"{port}", TestToken);

        // Assert
        exitCode.ShouldBe(1);
    }

    #endregion

    private static int GetUnusedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
