using AgentLedger.Samples.RefundAgent.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AgentLedger.Samples.RefundAgent.Tests.Extensions;

public class AuthenticationExtensionsTests
{
    private const string AllowedClientsKey = "Authentication:AllowedClients";

    #region AddSampleAuthentication

    // With no client configured the host could let everybody in or nobody; both would surprise, so it
    // does not start and names the key to set.
    [Fact]
    public void AddSampleAuthentication_GivenNoAllowedClient_ShouldThrow()
    {
        // Arrange
        var configuration = new ConfigurationBuilder().Build();

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => new ServiceCollection().AddSampleAuthentication(configuration))
            .Message.ShouldContain(AllowedClientsKey);
    }

    // An environment variable that is set to nothing overrides the client of appsettings.json; a
    // blank entry must not pass for a client.
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void AddSampleAuthentication_GivenABlankAllowedClient_ShouldThrow(string clientId)
    {
        // Arrange
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new($"{AllowedClientsKey}:0", "interactive.confidential"), new($"{AllowedClientsKey}:1", clientId)])
            .Build();

        // Act & Assert
        Should.Throw<InvalidOperationException>(() => new ServiceCollection().AddSampleAuthentication(configuration))
            .Message.ShouldContain(AllowedClientsKey);
    }

    #endregion
}
