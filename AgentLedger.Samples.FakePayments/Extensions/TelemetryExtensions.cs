using AgentLedger.Samples.FakePayments.Constants;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace AgentLedger.Samples.FakePayments.Extensions;

/// <summary>
/// Sends the traces, metrics and logs of the fake payment API to an OpenTelemetry collector.
/// </summary>
internal static class TelemetryExtensions
{
    public const string ServiceName = "fake-payments";

    /// <remarks>
    /// The exporter is added only when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> names a collector, such as
    /// the dashboard of the compose file, so the API runs without one too.
    /// </remarks>
    public static IServiceCollection AddSampleTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        var builder = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(ServiceName))
            .WithTracing(tracing => tracing.AddAspNetCoreInstrumentation(options => options.Filter = IsNoHealthCheck))
            .WithMetrics(metrics => metrics.AddAspNetCoreInstrumentation())
            .WithLogging();

        if (!string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            builder.UseOtlpExporter();
        }

        return services;
    }

    // The container asks for the health every few seconds; as traces, the checks would bury the others.
    private static bool IsNoHealthCheck(HttpContext context)
    {
        return !context.Request.Path.StartsWithSegments(RouteNames.Health);
    }
}
