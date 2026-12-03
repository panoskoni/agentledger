using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AgentLedger.EntityFrameworkCore.Extensions;

/// <summary>
/// Prepares the PostgreSQL database of a host.
/// </summary>
public static class ServiceProviderExtensions
{
    /// <summary>
    /// Creates or updates the journal tables in the <c>agentledger</c> schema.
    /// </summary>
    /// <remarks>
    /// Opt in: call it once at startup when the application may change its own schema. A team that
    /// does not let an application do that applies the idempotent SQL script of
    /// <c>dotnet ef migrations script --idempotent</c> instead.
    /// </remarks>
    public static async Task MigrateAgentLedgerDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        var contextFactory = services.GetRequiredService<IDbContextFactory<AgentLedgerDbContext>>();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await context.Database.MigrateAsync(cancellationToken);
    }
}
