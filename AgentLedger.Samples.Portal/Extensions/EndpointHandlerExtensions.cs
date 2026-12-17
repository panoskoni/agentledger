using AgentLedger.Samples.Portal.Handlers;

namespace AgentLedger.Samples.Portal.Extensions;

/// <summary>
/// Registers every endpoint handler and maps its endpoints.
/// </summary>
internal static class EndpointHandlerExtensions
{
    public static IServiceCollection AddEndpointHandlers(this IServiceCollection services)
    {
        services.AddSingleton<BaseHandler, HealthHandler>();
        services.AddSingleton<BaseHandler, RefundsHandler>();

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
