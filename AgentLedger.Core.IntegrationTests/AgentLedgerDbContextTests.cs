using AgentLedger.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace AgentLedger.Core.IntegrationTests;

// The model of the context against its migrations; it needs no database, so it runs also where the
// integration tests that need one are skipped.
public sealed class AgentLedgerDbContextTests
{
    #region HasPendingModelChanges

    // A change to an entity or its configuration without a migration would fail the migration of
    // every host at its start; the build must fail first.
    [Fact]
    public void HasPendingModelChanges_ShouldReturnFalse()
    {
        // Arrange
        var options = new DbContextOptionsBuilder<AgentLedgerDbContext>()
            .UseNpgsql("Host=localhost;Database=agentledger", npgsql => npgsql.MigrationsHistoryTable(AgentLedgerDbContext.MigrationsHistoryTable, AgentLedgerDbContext.Schema))
            .Options;
        using var sut = new AgentLedgerDbContext(options);

        // Act
        var hasPendingModelChanges = sut.Database.HasPendingModelChanges();

        // Assert
        hasPendingModelChanges.ShouldBeFalse();
    }

    #endregion
}
