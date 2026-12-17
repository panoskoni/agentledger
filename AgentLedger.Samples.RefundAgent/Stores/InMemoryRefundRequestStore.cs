using System.Collections.Concurrent;
using AgentLedger.Samples.RefundAgent.Models;

namespace AgentLedger.Samples.RefundAgent.Stores;

/// <summary>
/// Keeps the refund requests in memory, next to the in-memory journal, so <c>dotnet run</c> needs
/// no database; they are lost when the process ends, like the runs.
/// </summary>
internal sealed class InMemoryRefundRequestStore : IRefundRequestStore
{
    private readonly ConcurrentDictionary<Guid, RefundRequestRecord> _requests = new();

    public Task AddAsync(RefundRequestRecord request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_requests.TryAdd(request.RunId, request))
        {
            throw new InvalidOperationException($"The run {request.RunId} already has a request.");
        }

        return Task.CompletedTask;
    }

    public Task<RefundRequestRecord?> FindAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_requests.GetValueOrDefault(runId));
    }

    public Task<IReadOnlyList<RefundRequestRecord>> ListByOwnerAsync(string ownerId, int limit, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Newest(_requests.Values.Where(request => request.OwnerId == ownerId), limit));
    }

    public Task<IReadOnlyList<RefundRequestRecord>> ListRecentAsync(int limit, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Newest(_requests.Values, limit));
    }

    public Task<IReadOnlyList<RefundRequestRecord>> ListOlderAsync(RefundRequestRecord last, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(last);

        var older = _requests.Values.Where(request => request.CreatedAt < last.CreatedAt || (request.CreatedAt == last.CreatedAt && request.RunId < last.RunId));

        return Task.FromResult(Newest(older, limit));
    }

    // The run id breaks a tie of two requests made at the same time, as in the PostgreSQL store.
    private static IReadOnlyList<RefundRequestRecord> Newest(IEnumerable<RefundRequestRecord> requests, int limit)
    {
        return [.. requests.OrderByDescending(request => request.CreatedAt).ThenByDescending(request => request.RunId).Take(limit)];
    }
}
