using AgentLedger.Samples.RefundAgent.Data.Configurations;
using AgentLedger.Samples.RefundAgent.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace AgentLedger.Samples.RefundAgent.Data;

/// <summary>
/// The tables of the sample itself, next to the journal: who asked for which refund.
/// </summary>
/// <remarks>
/// The tables live in the <c>refunds</c> schema, with their own migration history, so they never
/// mix with the journal tables of AgentLedger in the same database.
/// </remarks>
internal sealed class RefundsDbContext(DbContextOptions<RefundsDbContext> options) : DbContext(options)
{
    public const string Schema = "refunds";

    public const string MigrationsHistoryTable = "__ef_migrations_history";

    public DbSet<RefundRequestEntity> Requests => Set<RefundRequestEntity>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Npgsql writes only UTC values to a timestamp with time zone, as in the journal.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfiguration(new RefundRequestEntityConfiguration());
    }

    // Converts a time to UTC on the way in and reads it back as stored.
    private sealed class UtcConverter() : ValueConverter<DateTimeOffset, DateTimeOffset>(value => value.ToUniversalTime(), value => value);
}
