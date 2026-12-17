using AgentLedger.Common.Abstractions;
using AgentLedger.EntityFrameworkCore.Stores;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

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
    /// - The connection string is checked here, without connecting, so a mistake in it stops the start
    ///   of the host and not its first run. A database that is down does not stop the start.
    /// </remarks>
    /// <param name="services">The host's service collection.</param>
    /// <param name="connectionString">The connection string of the PostgreSQL database.</param>
    /// <returns>The same service collection, so calls can be chained.</returns>
    /// <exception cref="ArgumentException">Npgsql cannot use the connection string; the inner exception says why.</exception>
    public static IServiceCollection AddAgentLedgerPostgreSql(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        EnsureUsable(connectionString);

        return services.AddPostgreSqlStore((_, options) => options.UseNpgsql(connectionString, ConfigureNpgsql));
    }

    /// <summary>
    /// Keeps the journal in PostgreSQL, through the <see cref="NpgsqlDataSource"/> that the host
    /// registered.
    /// </summary>
    /// <remarks>
    /// - For a host that configures its connections itself, for example with a password that changes or
    ///   with a data source it shares with other code. The host registers the data source, before or
    ///   after this call, and its container disposes it.
    /// - A generic host that registered none fails to start.
    /// - The data source must reach the primary server, because claims and steps are written; a
    ///   replica refuses them.
    /// - The rest is the same as with a connection string, the migrations included.
    /// </remarks>
    /// <param name="services">The host's service collection.</param>
    /// <returns>The same service collection, so calls can be chained.</returns>
    public static IServiceCollection AddAgentLedgerPostgreSql(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return services.AddPostgreSqlStore((provider, options) => options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), ConfigureNpgsql));
    }

    private static IServiceCollection AddPostgreSqlStore(this IServiceCollection services, Action<IServiceProvider, DbContextOptionsBuilder> configure)
    {
        services.AddPooledDbContextFactory<AgentLedgerDbContext>(configure);
        services.Replace(ServiceDescriptor.Singleton<IJournalStore, PostgreSqlJournalStore>());

        return services;
    }

    private static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql)
    {
        npgsql.MigrationsHistoryTable(AgentLedgerDbContext.MigrationsHistoryTable, AgentLedgerDbContext.Schema);
    }

    // Npgsql checks a connection string when a connection gets it, for example that it names a host, and
    // connects only when the connection is opened, which is how the store uses it. The message leaves
    // the reason to the inner exception, because Npgsql quotes the part it cannot read, and the caller
    // decides where that is logged.
    private static void EnsureUsable(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        try
        {
            new NpgsqlConnection(connectionString).Dispose();
        }
        catch (Exception exception)
        {
            throw new ArgumentException("The connection string of the AgentLedger journal is not valid for PostgreSQL.", nameof(connectionString), exception);
        }
    }
}
