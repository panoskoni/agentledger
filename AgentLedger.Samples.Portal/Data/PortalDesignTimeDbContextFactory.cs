using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace AgentLedger.Samples.Portal.Data;

/// <summary>
/// Creates the context for <c>dotnet ef migrations add</c>, which builds the model without a host
/// and never connects to the database.
/// </summary>
internal sealed class PortalDesignTimeDbContextFactory : IDesignTimeDbContextFactory<PortalDbContext>
{
    public PortalDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<PortalDbContext>()
            .UseNpgsql("Host=localhost;Database=agentledger", npgsql => npgsql.MigrationsHistoryTable(PortalDbContext.MigrationsHistoryTable, PortalDbContext.Schema))
            .Options;

        return new PortalDbContext(options);
    }
}
