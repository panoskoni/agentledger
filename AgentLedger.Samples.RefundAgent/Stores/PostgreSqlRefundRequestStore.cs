using AgentLedger.Samples.RefundAgent.Data;
using AgentLedger.Samples.RefundAgent.Data.Entities;
using AgentLedger.Samples.RefundAgent.Models;
using Microsoft.EntityFrameworkCore;

namespace AgentLedger.Samples.RefundAgent.Stores;

/// <summary>
/// Keeps the refund requests in PostgreSQL, in the database of the journal.
/// </summary>
/// <remarks>
/// Every operation opens its own short context from the pooled factory, so the store is a
/// singleton that holds no connection between calls, like the journal store.
/// </remarks>
internal sealed class PostgreSqlRefundRequestStore(IDbContextFactory<RefundsDbContext> contextFactory) : IRefundRequestStore
{
    public async Task AddAsync(RefundRequestRecord request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        context.Requests.Add(new RefundRequestEntity
        {
            RunId = request.RunId,
            OwnerId = request.OwnerId,
            OwnerName = request.OwnerName,
            Text = request.Text,
            CreatedAt = request.CreatedAt
        });
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<RefundRequestRecord?> FindAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await context.Requests.AsNoTracking().SingleOrDefaultAsync(request => request.RunId == runId, cancellationToken);

        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<RefundRequestRecord>> ListByOwnerAsync(string ownerId, int limit, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var entities = await Newest(context.Requests.AsNoTracking().Where(request => request.OwnerId == ownerId), limit)
            .ToListAsync(cancellationToken);

        return [.. entities.Select(ToRecord)];
    }

    public async Task<IReadOnlyList<RefundRequestRecord>> ListRecentAsync(int limit, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var entities = await Newest(context.Requests.AsNoTracking(), limit).ToListAsync(cancellationToken);

        return [.. entities.Select(ToRecord)];
    }

    public async Task<IReadOnlyList<RefundRequestRecord>> ListOlderAsync(RefundRequestRecord last, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(last);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        // The first condition alone bounds the read of the index on the time; the second one takes the
        // requests of the same instant apart.
        var older = context.Requests.AsNoTracking()
            .Where(request => request.CreatedAt <= last.CreatedAt)
            .Where(request => request.CreatedAt < last.CreatedAt || request.RunId < last.RunId);
        var entities = await Newest(older, limit).ToListAsync(cancellationToken);

        return [.. entities.Select(ToRecord)];
    }

    // The run id breaks a tie of two requests made at the same time, so a page keeps its order.
    private static IQueryable<RefundRequestEntity> Newest(IQueryable<RefundRequestEntity> requests, int limit)
    {
        return requests.OrderByDescending(request => request.CreatedAt).ThenByDescending(request => request.RunId).Take(limit);
    }

    private static RefundRequestRecord ToRecord(RefundRequestEntity entity)
    {
        return new RefundRequestRecord(entity.RunId, entity.OwnerId, entity.OwnerName, entity.Text, entity.CreatedAt);
    }
}
