namespace AgentLedger.Common.Models;

/// <summary>
/// The right of one host to execute a run until <see cref="ExpiresAt"/>.
/// </summary>
/// <remarks>
/// - A host claims a run before it executes it, renews the lease while it does, and releases it
///   when it is done. A run whose lease expired can be claimed by another host.
/// - Every claim raises <see cref="FencingToken"/>, and every write to the run carries the token it
///   was claimed with. A host whose lease was taken over, for example after a long pause of its
///   process, writes with an old token and is refused with <c>AGLS0301-01</c>.
/// </remarks>
public sealed record RunLease
{
    /// <summary>
    /// The run the lease is on.
    /// </summary>
    public required Guid RunId { get; init; }

    /// <summary>
    /// The host that holds the lease.
    /// </summary>
    public required string Owner { get; init; }

    /// <summary>
    /// The number of the claim; every claim of the run raises it by one.
    /// </summary>
    public required long FencingToken { get; init; }

    /// <summary>
    /// The time after which another host may claim the run.
    /// </summary>
    public required DateTimeOffset ExpiresAt { get; init; }
}
