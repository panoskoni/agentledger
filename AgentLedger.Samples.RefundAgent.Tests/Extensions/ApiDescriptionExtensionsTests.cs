using System.Net;
using System.Text.Json;
using AgentLedger.Common.Models;
using AgentLedger.Samples.RefundAgent.Tests.Fixtures;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace AgentLedger.Samples.RefundAgent.Tests.Extensions;

public sealed class ApiDescriptionExtensionsTests : IAsyncDisposable
{
    private readonly RefundAgentFactory _factory = new();

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync()
    {
        return _factory.DisposeAsync();
    }

    #region AddApiDescription

    // The document is committed and built on Windows and on Linux. A line ending taken over from the
    // checkout would change it with the machine, and CI would call that a drift.
    [Fact]
    public async Task AddApiDescription_ShouldDescribeTheApiWithoutALineEndingOfTheCheckout()
    {
        // Act
        var document = await DescribeAsync();

        // Assert
        document.ShouldContain("\\n");
        document.ShouldNotContain("\\r");
    }

    // The React app takes its types from the schemas: a status as a plain string, or a count as a
    // number or a string, would compile there and say nothing.
    [Fact]
    public async Task AddApiDescription_ShouldListTheStatusesAndGiveACountOneType()
    {
        // Act
        using var document = JsonDocument.Parse(await DescribeAsync());

        // Assert
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        schemas.GetProperty(nameof(RunStatus)).GetProperty("enum").EnumerateArray().Select(value => value.GetString()).ShouldBe(Enum.GetNames<RunStatus>());
        schemas.GetProperty(nameof(StepStatus)).GetProperty("enum").EnumerateArray().Select(value => value.GetString()).ShouldBe(Enum.GetNames<StepStatus>());
        schemas.GetProperty("RefundOutcome").GetProperty("enum").EnumerateArray().Select(value => value.GetString()).ShouldBe(["Refunded", "NotRefunded"]);
        schemas.GetProperty("RefundSummaryResponse").GetProperty("properties").GetProperty("total").GetProperty("type").GetString().ShouldBe("integer");
    }

    // The document comes from the build alone; a route for it would be one more to secure.
    [Fact]
    public async Task AddApiDescription_ShouldNotServeTheDocument()
    {
        // Arrange
        var client = _factory.CreateClient(TestTokens.Alice);

        // Act
        var response = await client.GetAsync("/openapi/v1.json", TestToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    #endregion

    private async Task<string> DescribeAsync()
    {
        var provider = _factory.Services.GetRequiredKeyedService<IOpenApiDocumentProvider>("v1");
        var document = await provider.GetOpenApiDocumentAsync(TestToken);

        return await document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_2, TestToken);
    }
}
