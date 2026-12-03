using AgentLedger.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace AgentLedger.EntityFrameworkCore;

/// <summary>
/// The journal tables of AgentLedger, in their own schema.
/// </summary>
/// <remarks>
/// The tables live in the <c>agentledger</c> schema, with their own migration history, so they
/// never mix with the tables of the host's database.
/// </remarks>
public sealed class AgentLedgerDbContext(DbContextOptions<AgentLedgerDbContext> options) : DbContext(options)
{
    public const string Schema = "agentledger";

    public const string MigrationsHistoryTable = "__ef_migrations_history";

    internal DbSet<RunEntity> Runs => Set<RunEntity>();

    internal DbSet<StepEntity> Steps => Set<StepEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AgentLedgerDbContext).Assembly);
    }
}
