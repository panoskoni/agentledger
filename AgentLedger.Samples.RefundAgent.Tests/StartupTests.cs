using AgentLedger.Samples.RefundAgent.Tests.Fixtures;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentLedger.Samples.RefundAgent.Tests;

public sealed class StartupTests : IAsyncDisposable
{
    private readonly RefundAgentFactory _factory = new();

    public ValueTask DisposeAsync()
    {
        return _factory.DisposeAsync();
    }

    #region ConfigureServices

    // An approval is the decision of a person. A host that started and ignored the entry would leave
    // the operator with an approver who never can approve; the message names the entry to correct.
    [Theory]
    [InlineData("client:refund-importer")]
    [InlineData("Client:refund-importer")]
    [InlineData(" client:refund-importer")]
    [InlineData("refund-importer")]
    [InlineData(" refund-importer ")]
    [InlineData(" ")]
    public async Task ConfigureServices_GivenAnApproverThatIsNotAUser_ShouldNotStart(string approver)
    {
        // Arrange
        await using var factory = _factory.WithWebHostBuilder(builder => builder.UseSetting("Refunds:Approvers:1", approver));

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => factory.CreateClient()).Message.ShouldContain("Refunds:Approvers:1");
    }

    // The same refusal for the clients, through the whole start of the host.
    [Fact]
    public async Task ConfigureServices_GivenABlankAllowedClient_ShouldNotStart()
    {
        // Arrange
        await using var factory = _factory.WithWebHostBuilder(builder => builder.UseSetting("Authentication:AllowedClients:0", string.Empty));

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => factory.CreateClient()).Message.ShouldContain("Authentication:AllowedClients");
    }

    // A build starts the host to read its endpoints. A hosted service would execute the runs of
    // whatever journal the build found.
    [Fact]
    public async Task ConfigureServices_GivenABuildThatReadsTheEndpoints_ShouldRegisterNoHostedService()
    {
        // Act
        await using var app = CreateApp(new Startup(CreateConfiguration(), describesApiOnly: true));

        // Assert
        app.Services.GetServices<IHostedService>().ShouldAllBe(service => service.GetType().Namespace == "Microsoft.AspNetCore.Hosting");
    }

    #endregion

    #region ConfigureAsync

    // The connection string is often in the environment of the machine that builds. The build must
    // not migrate that database, and must not fail when it is down; only a real start uses it.
    [Fact]
    public async Task ConfigureAsync_GivenABuildThatReadsTheEndpoints_ShouldNotOpenTheDatabase()
    {
        // Arrange
        var build = new Startup(CreateConfiguration(), describesApiOnly: true);
        var start = new Startup(CreateConfiguration());
        await using var builtApp = CreateApp(build);
        await using var startedApp = CreateApp(start);

        // Act & Assert
        await Should.NotThrowAsync(() => build.ConfigureAsync(builtApp));
        (await Should.ThrowAsync<Exception>(() => start.ConfigureAsync(startedApp))).ToString().ShouldContain("Failed to connect to 127.0.0.1:1");
    }

    #endregion

    // A database that nobody serves: port 1 refuses every connection at once.
    private static IConfiguration CreateConfiguration()
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:AgentLedger"] = "Host=127.0.0.1;Port=1;Database=agentledger;Username=nobody",
                ["Authentication:AllowedClients:0"] = TestTokens.Machine.ClientId
            })
            .Build();
    }

    private static WebApplication CreateApp(Startup startup)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        startup.ConfigureServices(builder.Services);

        return builder.Build();
    }
}
