namespace AgentLedger.Core.Options;

/// <summary>
/// How a runner claims the runs it executes.
/// </summary>
/// <remarks>
/// Register an instance before <c>AddAgentLedger()</c> to change the defaults; every host that
/// shares a database needs the same lease duration.
/// </remarks>
public sealed class WorkflowRunnerOptions
{
    /// <summary>
    /// The name this runner claims runs under; <c>null</c> for the machine name and a new version 7
    /// GUID, so two processes on one machine never share a name.
    /// </summary>
    public string? Owner { get; init; }

    /// <summary>
    /// How long a lease lasts without a renewal. 30 seconds by default.
    /// </summary>
    // 30 seconds: a host that crashed blocks its runs for at most half a minute, after which the next
    // look of another host's resumer takes them over, while a pause of a healthy host, such as a long garbage collection, stays far
    // below it.
    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How often a runner renews the leases of the runs it executes. 10 seconds by default, and at
    /// most half of <see cref="LeaseDuration"/>.
    /// </summary>
    // A third of the lease duration, so a lease survives renewals that fail, for example while the
    // database fails over: after a failure the attempts come closer together, and the last one is
    // sent just before the lease ends.
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(10);
}
