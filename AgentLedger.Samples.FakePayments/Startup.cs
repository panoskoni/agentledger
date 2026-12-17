using AgentLedger.Samples.FakePayments.Extensions;
using AgentLedger.Samples.FakePayments.Options;
using AgentLedger.Samples.FakePayments.Services;

namespace AgentLedger.Samples.FakePayments;

/// <summary>
/// Wires the fake payment API: its options, the ledger of charges, telemetry and the endpoints.
/// </summary>
internal class Startup(IConfiguration configuration)
{
    public void ConfigureServices(IServiceCollection services)
    {
        var options = configuration.GetSection(FakePaymentsOptions.SectionName).Get<FakePaymentsOptions>() ?? new FakePaymentsOptions();

        services.AddSingleton(options);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ChargeLedger>();
        services.AddSampleTelemetry(configuration);
        services.AddEndpointHandlers();
    }

    public Task ConfigureAsync(WebApplication app)
    {
        app.MapEndpointHandlers();

        return Task.CompletedTask;
    }
}
