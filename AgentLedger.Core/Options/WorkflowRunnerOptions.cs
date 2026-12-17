namespace AgentLedger.Core.Options;

/// <summary>
/// How a runner claims the runs it executes.
/// </summary>
/// <remarks>
/// - A host sets them with <c>services.Configure&lt;WorkflowRunnerOptions&gt;(...)</c>, from a
///   configuration section or in code, and the values are checked when the host starts.
/// - Hosts that share a database may have different lease durations: the store keeps the end of each
///   lease, so every host judges the runs of the others by it and not by its own duration.
/// - The runner reads them once, when it is created, so a later change has no effect until the host
///   starts again.
/// - The properties have a setter, because the source generator of the configuration binder skips
///   properties with <c>init</c> without a word.
/// </remarks>
public sealed class WorkflowRunnerOptions
{
    /// <summary>
    /// The name this runner claims runs under; <c>null</c> for the machine name and a new version 7
    /// GUID, so two processes on one machine never share a name.
    /// </summary>
    public string? Owner { get; set; }

    /// <summary>
    /// How long a lease lasts without a renewal. 30 seconds by default.
    /// </summary>
    // 30 seconds: a host that crashed blocks its runs for at most half a minute, after which the next
    // look of another host's resumer takes them over, while a pause of a healthy host, such as a long
    // garbage collection, stays far below it.
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How often a runner renews the leases of the runs it executes. 10 seconds by default, and at
    /// most half of <see cref="LeaseDuration"/>.
    /// </summary>
    // A third of the lease duration, so a lease survives renewals that fail, for example while the
    // database fails over: after a failure the attempts come closer together, and the last one is
    // sent just before the lease ends.
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(10);
}
