using AgentLedger.Samples.Portal.Constants;
using AgentLedger.Samples.Portal.Extensions;
using AgentLedger.Samples.Portal.Options;
using Duende.Bff;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgentLedger.Samples.Portal;

/// <summary>
/// Wires the portal host: the backend for frontend of the React app, which signs users in, keeps
/// their tokens on the server and forwards the API calls to the refund agent, then serves the app.
/// </summary>
/// <remarks>
/// With a connection string named <c>Portal</c> the sessions and the Data Protection keys live in
/// PostgreSQL and the host applies the migrations at startup; without one they live in memory, so
/// <c>dotnet run</c> needs no database.
/// </remarks>
internal class Startup(IConfiguration configuration)
{
    private readonly string? _connectionString = configuration.GetConnectionString("Portal");

    public void ConfigureServices(IServiceCollection services)
    {
        var portalOptions = configuration.GetSection(PortalOptions.SectionName).Get<PortalOptions>() ?? new PortalOptions();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(portalOptions);
        services.AddPortalBff(portalOptions, _connectionString, UsesHttps(configuration));
        services.AddAuthorization();
        services.AddEndpointHandlers();
    }

    public async Task ConfigureAsync(WebApplication app)
    {
        if (!string.IsNullOrWhiteSpace(_connectionString))
        {
            await app.Services.MigratePortalDatabaseAsync();
        }

        // First, because the BFF pre-processing already answers the OpenID Connect callbacks.
        app.UseSecurityHeaders();
        app.UseBffPreProcessing();
        app.UseStaticFiles();
        app.UseAuthentication();
        app.UseRouting();
        app.UseBff();
        app.UseAuthorization();

        // UseBffPostProcessing is left out: it only adds frontend-configured remote routes and index
        // pages, which the portal does not use, and would map the management endpoints twice.
        app.MapBffManagementEndpoints();
        app.MapEndpointHandlers();

        // The React app routes in the browser, so a deep link such as /refunds/{runId} gets the app.
        // Unknown /api and /bff paths stay 404, so the client never parses the page as JSON; their
        // literal prefix wins over the catch-all of the app fallback.
        app.MapFallback(RouteNames.ApiFallback, () => Results.NotFound());
        app.MapFallback(RouteNames.BffFallback, () => Results.NotFound());
        app.MapFallbackToFile(RouteNames.IndexFile);
    }

    // The cookies and the response mode depend on the scheme the browser uses. The host reads it from
    // the addresses it listens on, as ASPNETCORE_URLS or ASPNETCORE_HTTPS_PORTS give them.
    private static bool UsesHttps(IConfiguration configuration)
    {
        var urls = configuration["urls"] ?? string.Empty;

        return urls.Contains("https://", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(configuration["https_ports"]);
    }
}
