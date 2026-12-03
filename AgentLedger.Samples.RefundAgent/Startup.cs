using AgentLedger.Hosting.Extensions;
using AgentLedger.Samples.RefundAgent.Extensions;

namespace AgentLedger.Samples.RefundAgent;

/// <summary>
/// Wires the sample host: AgentLedger itself, then the endpoint handlers.
/// </summary>
internal class Startup
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddAgentLedger();
        services.AddEndpointHandlers();
    }

    public void Configure(WebApplication app)
    {
        app.MapEndpointHandlers();
    }
}
