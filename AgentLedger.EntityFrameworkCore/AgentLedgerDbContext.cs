using AgentLedger.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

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

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Npgsql writes only UTC values to a timestamp with time zone, so a time with another
        // offset, from a custom clock or a caller of the store, is stored as the same instant in
        // UTC instead of failing the write.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AgentLedgerDbContext).Assembly);
    }

    // Converts a time to UTC on the way in and reads it back as stored.
    private sealed class UtcConverter() : ValueConverter<DateTimeOffset, DateTimeOffset>(value => value.ToUniversalTime(), value => value);
}
