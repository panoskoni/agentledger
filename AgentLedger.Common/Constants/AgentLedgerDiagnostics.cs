namespace AgentLedger.Common.Constants;

/// <summary>
/// The names under which AgentLedger emits its traces and metrics, so a host can subscribe to them.
/// </summary>
/// <remarks>
/// - AgentLedger uses only <c>System.Diagnostics</c>, so it references no OpenTelemetry package. A
///   host that uses OpenTelemetry adds <c>AddSource(AgentLedgerDiagnostics.ActivitySourceName)</c> to
///   its tracing and <c>AddMeter(AgentLedgerDiagnostics.MeterName)</c> to its metrics.
/// - The spans follow the OpenTelemetry semantic conventions for generative AI where they apply.
///   Those conventions are still marked as in development, so attribute names can change; every
///   change is noted in the changelog.
/// - The spans and metrics carry no inputs, outputs or exception messages, because those can hold
///   personal data.
/// </remarks>
public static class AgentLedgerDiagnostics
{
    /// <summary>
    /// The name of the <see cref="System.Diagnostics.ActivitySource"/> of runs and steps.
    /// </summary>
    public const string ActivitySourceName = "AgentLedger";

    /// <summary>
    /// The name of the <see cref="System.Diagnostics.Metrics.Meter"/> of runs, steps and leases.
    /// </summary>
    public const string MeterName = "AgentLedger";
}
