using AgentLedger.Samples.RefundAgent.Data;
using AgentLedger.Samples.RefundAgent.Services;
using AgentLedger.Samples.RefundAgent.Stores;
using Microsoft.EntityFrameworkCore;

namespace AgentLedger.Samples.RefundAgent.Extensions;

/// <summary>
/// Registers the store of the refund requests and prepares its tables.
/// </summary>
internal static class RefundRequestStoreExtensions
{
    /// <summary>
    /// Keeps the refund requests in PostgreSQL when a connection string is given, otherwise in
    /// memory, the same way the journal is kept, and counts them for the summary.
    /// </summary>
    public static IServiceCollection AddRefundRequestStore(this IServiceCollection services, string? connectionString)
    {
        services.AddSingleton<RefundSummaryCounter>();

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddSingleton<IRefundRequestStore, InMemoryRefundRequestStore>();

            return services;
        }

        services.AddPooledDbContextFactory<RefundsDbContext>(options => options.UseNpgsql(
            connectionString,
            npgsql => npgsql.MigrationsHistoryTable(RefundsDbContext.MigrationsHistoryTable, RefundsDbContext.Schema)));
        services.AddSingleton<IRefundRequestStore, PostgreSqlRefundRequestStore>();

        return services;
    }

    /// <summary>
    /// Creates or updates the tables of the refund requests in the <c>refunds</c> schema.
    /// </summary>
    public static async Task MigrateRefundsDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var contextFactory = services.GetRequiredService<IDbContextFactory<RefundsDbContext>>();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await context.Database.MigrateAsync(cancellationToken);
    }
}
