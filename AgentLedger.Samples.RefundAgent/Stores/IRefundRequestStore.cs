using AgentLedger.Samples.RefundAgent.Models;

namespace AgentLedger.Samples.RefundAgent.Stores;

/// <summary>
/// Keeps who asked for which refund, so a caller sees only their own refunds.
/// </summary>
/// <remarks>
/// The library knows runs, not people, so the owner of a run is kept by the sample.
/// </remarks>
internal interface IRefundRequestStore
{
    /// <summary>
    /// Stores the request of a run that was just enqueued.
    /// </summary>
    Task AddAsync(RefundRequestRecord request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the request of a run, or <c>null</c> when the run has none.
    /// </summary>
    Task<RefundRequestRecord?> FindAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns up to <paramref name="limit"/> requests of one owner, newest first.
    /// </summary>
    Task<IReadOnlyList<RefundRequestRecord>> ListByOwnerAsync(string ownerId, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns up to <paramref name="limit"/> requests of every owner, newest first.
    /// </summary>
    Task<IReadOnlyList<RefundRequestRecord>> ListRecentAsync(int limit, CancellationToken cancellationToken = default);
}
