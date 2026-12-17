using AgentLedger.Common.Constants;
using AgentLedger.Samples.RefundAgent.Constants;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace AgentLedger.Samples.RefundAgent.Extensions;

/// <summary>
/// Sends the traces, metrics and logs of the refund agent to an OpenTelemetry collector.
/// </summary>
internal static class TelemetryExtensions
{
    public const string ServiceName = "refund-agent";

    // The source and meter of the telemetry chat client of Microsoft.Extensions.AI, which records
    // the inference spans and the token usage of the model calls.
    private const string ChatClientTelemetryName = "Experimental.Microsoft.Extensions.AI";

    /// <remarks>
    /// The exporter is added only when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> names a collector, such as
    /// the dashboard of the compose file, so the host runs without one too.
    /// </remarks>
    public static IServiceCollection AddSampleTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        var builder = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(ServiceName))
            .WithTracing(tracing => tracing
                .AddSource(AgentLedgerDiagnostics.ActivitySourceName)
                .AddSource(ChatClientTelemetryName)
                .AddAspNetCoreInstrumentation(options => options.Filter = IsNoHealthCheck)
                .AddHttpClientInstrumentation()
                .AddNpgsql()
                .SetSampler(new ParentBasedSampler(new SkipStandaloneDatabaseSpansSampler())))
            .WithMetrics(metrics => metrics
                .AddMeter(AgentLedgerDiagnostics.MeterName)
                .AddMeter(ChatClientTelemetryName)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation())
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

    // The resumer looks for runs every 10 seconds, and each of its queries would be a trace of its
    // own that buries the traces of the runs. A database span is kept only inside another span, such
    // as the span of a run or a request; the parent-based sampler applies this to the root spans.
    private sealed class SkipStandaloneDatabaseSpansSampler : Sampler
    {
        private const string NpgsqlSpanName = "postgresql";

        public override SamplingResult ShouldSample(in SamplingParameters samplingParameters)
        {
            return new SamplingResult(samplingParameters.Name == NpgsqlSpanName ? SamplingDecision.Drop : SamplingDecision.RecordAndSample);
        }
    }
}
