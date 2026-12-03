using AgentLedger.EntityFrameworkCore.Extensions;
using AgentLedger.Hosting.Extensions;
using AgentLedger.Samples.RefundAgent.Extensions;
using AgentLedger.Samples.RefundAgent.Workflows;

namespace AgentLedger.Samples.RefundAgent;

/// <summary>
/// Wires the sample host: AgentLedger with its store and resumer, the refund workflow with its
/// model and tools, telemetry, then the endpoint handlers.
/// </summary>
/// <remarks>
/// With a connection string named <c>AgentLedger</c> the journal lives in PostgreSQL and the host
/// applies the migrations at startup; without one it lives in memory, so <c>dotnet run</c> needs no
/// database.
/// </remarks>
internal class Startup(IConfiguration configuration)
{
    private readonly string? _connectionString = configuration.GetConnectionString("AgentLedger");

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddAgentLedger();
        if (!string.IsNullOrWhiteSpace(_connectionString))
        {
            services.AddAgentLedgerPostgreSql(_connectionString);
        }

        services.AddAgentLedgerResumer();
        services.AddRefundWorkflow(configuration);
        services.AddAgentLedgerWorkflow<RefundWorkflow>();
        services.AddSampleTelemetry(configuration);
        services.AddEndpointHandlers();
    }

    public async Task ConfigureAsync(WebApplication app)
    {
        if (!string.IsNullOrWhiteSpace(_connectionString))
        {
            await app.Services.MigrateAgentLedgerDatabaseAsync();
        }

        app.MapEndpointHandlers();
    }
}
