using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace AgentLedger.Samples.RefundAgent.Data;

/// <summary>
/// Creates the context for <c>dotnet ef migrations add</c>, which builds the model without the host
/// and never connects to the database.
/// </summary>
internal sealed class RefundsDesignTimeDbContextFactory : IDesignTimeDbContextFactory<RefundsDbContext>
{
    public RefundsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<RefundsDbContext>()
            .UseNpgsql("Host=localhost;Database=agentledger", npgsql => npgsql.MigrationsHistoryTable(RefundsDbContext.MigrationsHistoryTable, RefundsDbContext.Schema))
            .Options;

        return new RefundsDbContext(options);
    }
}
