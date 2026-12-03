using System.Text;
using Duende.Bff.EntityFramework;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace AgentLedger.Samples.Portal.Data;

/// <summary>
/// The server-side sessions of the portal and its Data Protection keys, in their own schema.
/// </summary>
/// <remarks>
/// The tables live in the <c>portal</c> schema, with their own migration history, so they can share
/// a database with the journal and the refunds without mixing with them.
/// </remarks>
internal sealed class PortalDbContext : SessionDbContext<PortalDbContext>, IDataProtectionKeyContext
{
    public const string Schema = "portal";

    public const string MigrationsHistoryTable = "__ef_migrations_history";

    public PortalDbContext(DbContextOptions<PortalDbContext> options) : base(options)
    {
        // Set here rather than through the options of the session store, so the migrations tool
        // builds the same model without a host.
        StoreOptions = new SessionStoreOptions
        {
            DefaultSchema = Schema,
            UserSessions = new TableConfiguration("user_sessions"),
        };
    }

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<DataProtectionKey>().ToTable("data_protection_keys");

        // snake_case columns and lower-case keys and indexes, like the journal tables of AgentLedger.
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                property.SetColumnName(ToSnakeCase(property.Name));
            }

            foreach (var key in entityType.GetKeys())
            {
                key.SetName(key.GetName()!.ToLowerInvariant());
            }

            foreach (var index in entityType.GetIndexes())
            {
                index.SetDatabaseName(index.GetDatabaseName()!.ToLowerInvariant());
            }
        }
    }

    private static string ToSnakeCase(string name)
    {
        var builder = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(name[i]));
        }

        return builder.ToString();
    }
}
