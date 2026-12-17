using AgentLedger.Samples.RefundAgent.Tests.Fixtures;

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

    #endregion
}
