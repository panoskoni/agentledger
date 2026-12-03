using AgentLedger.Samples.FakePayments.Handlers;

namespace AgentLedger.Samples.FakePayments.Extensions;

/// <summary>
/// Registers every endpoint handler and maps its endpoints.
/// </summary>
internal static class EndpointHandlerExtensions
{
    public static IServiceCollection AddEndpointHandlers(this IServiceCollection services)
    {
        services.AddSingleton<BaseHandler, ChargesHandler>();
        services.AddSingleton<BaseHandler, HealthHandler>();

        return services;
    }

    public static WebApplication MapEndpointHandlers(this WebApplication app)
    {
        foreach (var handler in app.Services.GetServices<BaseHandler>())
        {
            handler.MapEndpoints(app);
        }

        return app;
    }
}
