namespace AgentLedger.Common.Models;

/// <summary>
/// A lease that a host asks the store for: who wants it, and for how long.
/// </summary>
/// <remarks>
/// It carries a duration and no time of day, because the store alone decides when a lease starts
/// and ends. Hosts whose clocks differ then still agree on who holds a run.
/// </remarks>
public sealed record LeaseRequest
{
    /// <summary>
    /// The name of the host, which the lease is stored under.
    /// </summary>
    public required string Owner { get; init; }

    /// <summary>
    /// How long the lease lasts from the moment the store grants it.
    /// </summary>
    public required TimeSpan Duration { get; init; }
}
