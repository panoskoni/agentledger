using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(AgentLedger.Core.IntegrationTests.Fixtures.PostgreSqlFixture))]

namespace AgentLedger.Core.IntegrationTests.Fixtures;

/// <summary>
/// One PostgreSQL container for the whole test run, and a fresh database for every test.
/// </summary>
/// <remarks>
/// - Starting a container takes seconds and creating a database milliseconds, so the tests share
///   the container and never share data.
/// - Set <c>AGENTLEDGER_SKIP_INTEGRATION_TESTS</c> to <c>true</c> where no Linux containers can run,
///   such as the Windows jobs of CI; the tests are then reported as skipped.
/// </remarks>
public sealed class PostgreSqlFixture : IAsyncLifetime
{
    public const string SkipVariable = "AGENTLEDGER_SKIP_INTEGRATION_TESTS";

    // Pinned, so a new image never changes a test run unnoticed. 18.7 is the newest minor release of
    // the newest major version that has had its first fixes; 19.0 is the first release of its line.
    private const string Image = "postgres:18.7-alpine";

    private PostgreSqlContainer? _container;

    private static bool IsSkipped => Environment.GetEnvironmentVariable(SkipVariable) is "true" or "1";

    public async ValueTask InitializeAsync()
    {
        if (IsSkipped)
        {
            return;
        }

        _container = new PostgreSqlBuilder(Image).Build();
        await _container.StartAsync();
    }

    /// <summary>
    /// Creates an empty database for one test and returns its connection string.
    /// </summary>
    public async Task<string> CreateDatabaseAsync()
    {
        Assert.SkipWhen(IsSkipped, $"{SkipVariable} is set, so no PostgreSQL container runs.");

        var databaseName = $"test_{Guid.CreateVersion7():N}";
        await using (var connection = new NpgsqlConnection(_container!.GetConnectionString()))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", connection);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        return new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = databaseName }.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
