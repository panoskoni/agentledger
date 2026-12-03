using AgentLedger.Common.Abstractions;
using AgentLedger.EntityFrameworkCore.Stores;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgentLedger.EntityFrameworkCore.Extensions;

/// <summary>
/// Registers the PostgreSQL journal store in a host's service collection.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Keeps the journal in PostgreSQL instead of in memory.
    /// </summary>
    /// <remarks>
    /// - Replaces the journal store whether it is called before or after <c>AddAgentLedger()</c>.
    /// - The tables live in the <c>agentledger</c> schema; create them with
    ///   <see cref="ServiceProviderExtensions.MigrateAgentLedgerDatabaseAsync"/> at startup or with
    ///   the SQL script of <c>dotnet ef migrations script --idempotent</c>.
    /// - Every host that shares the database can resume the runs of the others, under leases.
    /// </remarks>
    /// <param name="services">The host's service collection.</param>
    /// <param name="connectionString">The connection string of the PostgreSQL database.</param>
    /// <returns>The same service collection, so calls can be chained.</returns>
    public static IServiceCollection AddAgentLedgerPostgreSql(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddPooledDbContextFactory<AgentLedgerDbContext>(options => options.UseNpgsql(
            connectionString,
            npgsql => npgsql.MigrationsHistoryTable(AgentLedgerDbContext.MigrationsHistoryTable, AgentLedgerDbContext.Schema)));
        services.Replace(ServiceDescriptor.Singleton<IJournalStore, PostgreSqlJournalStore>());

        return services;
    }
}
