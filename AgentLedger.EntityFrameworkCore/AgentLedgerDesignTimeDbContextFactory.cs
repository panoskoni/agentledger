using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace AgentLedger.EntityFrameworkCore;

/// <summary>
/// Creates the context for <c>dotnet ef migrations add</c>, which builds the model without a host
/// and never connects to the database.
/// </summary>
internal sealed class AgentLedgerDesignTimeDbContextFactory : IDesignTimeDbContextFactory<AgentLedgerDbContext>
{
    public AgentLedgerDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AgentLedgerDbContext>()
            .UseNpgsql("Host=localhost;Database=agentledger", npgsql => npgsql.MigrationsHistoryTable(AgentLedgerDbContext.MigrationsHistoryTable, AgentLedgerDbContext.Schema))
            .Options;

        return new AgentLedgerDbContext(options);
    }
}
