using AgentLedger.EntityFrameworkCore.Extensions;
using AgentLedger.Hosting.Extensions;
using AgentLedger.Samples.RefundAgent.Extensions;
using AgentLedger.Samples.RefundAgent.Workflows;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgentLedger.Samples.RefundAgent;

/// <summary>
/// Wires the sample host: AgentLedger with its store and resumer, the refund workflow with its
/// model and tools, the owners of the refunds, authentication, telemetry, then the endpoint
/// handlers.
/// </summary>
/// <remarks>
/// With a connection string named <c>AgentLedger</c> the journal and the owners of the refunds live
/// in PostgreSQL and the host applies the migrations at startup; without one they live in memory,
/// so <c>dotnet run</c> needs no database.
/// </remarks>
/// <param name="configuration">The configuration of the host.</param>
/// <param name="describesApiOnly">
/// Whether the host starts only so that a build can read its endpoints. It then opens no database and
/// starts no hosted service, whatever the configuration says.
/// </param>
internal class Startup(IConfiguration configuration, bool describesApiOnly = false)
{
    // A build must not depend on the environment of whoever runs it, and must never migrate the
    // database that environment names.
    private readonly string? _connectionString = describesApiOnly ? null : configuration.GetConnectionString("AgentLedger");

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
        services.AddRefundRequestStore(_connectionString);
        services.AddSampleAuthentication(configuration);
        services.AddSampleJson();
        services.AddApiDescription();
        services.AddEndpointHandlers();

        if (describesApiOnly)
        {
            // The web server is not among them: the host adds it after this method.
            services.RemoveAll<IHostedService>();

            return;
        }

        services.AddSampleTelemetry(configuration);
    }

    public async Task ConfigureAsync(WebApplication app)
    {
        if (!string.IsNullOrWhiteSpace(_connectionString))
        {
            await app.Services.MigrateAgentLedgerDatabaseAsync();
            await app.Services.MigrateRefundsDatabaseAsync();
        }

        app.UseAuthentication();
        app.UseAuthorization();
        app.MapEndpointHandlers();
    }
}
