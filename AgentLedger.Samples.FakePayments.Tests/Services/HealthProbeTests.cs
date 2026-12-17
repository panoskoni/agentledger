using System.Net;
using System.Net.Sockets;
using AgentLedger.Samples.FakePayments.Services;
using AgentLedger.Samples.FakePayments.Tests.Fixtures;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace AgentLedger.Samples.FakePayments.Tests.Services;

public sealed class HealthProbeTests : IAsyncDisposable
{
    private readonly FakePaymentsFactory _factory = new(lateAnswerProbability: 0);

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

    // A host that answers with an error is up but not well; only the status tells.
    [Fact]
    public async Task RunAsync_GivenAnAnswerThatIsAnError_ShouldReturnOne()
    {
        // Arrange
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().UseUrls("http://127.0.0.1:0");
        await using var host = builder.Build();
        host.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;

            return Task.CompletedTask;
        });
        await host.StartAsync(TestToken);

        // Act
        var exitCode = await HealthProbe.RunAsync($"{new Uri(host.Urls.Single()).Port}", TestToken);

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
