using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(AgentLedger.Samples.RefundAgent.Tests.Fixtures.PostgreSqlFixture))]

namespace AgentLedger.Samples.RefundAgent.Tests.Fixtures;

/// <summary>
/// One PostgreSQL container for the tests of the PostgreSQL request store, and a fresh database for
/// every test.
/// </summary>
/// <remarks>
/// - The container starts with the first database a test asks for, so a filtered run that needs none
///   needs no Docker either.
/// - Set <c>AGENTLEDGER_SKIP_INTEGRATION_TESTS</c> to <c>true</c> where no Linux containers can run, as
///   for the integration tests of the library; the tests are then reported as skipped.
/// </remarks>
public sealed class PostgreSqlFixture : IAsyncDisposable
{
    private const string SkipVariable = "AGENTLEDGER_SKIP_INTEGRATION_TESTS";

    // The image of the compose file and of the integration tests of the library.
    private const string Image = "postgres:18.7-alpine";

    private readonly PostgreSqlContainer? _container = IsSkipped ? null : new PostgreSqlBuilder(Image).Build();
    private readonly SemaphoreSlim _startLock = new(initialCount: 1);
    private bool _started;

    private static bool IsSkipped => Environment.GetEnvironmentVariable(SkipVariable) is "true" or "1";

    /// <summary>
    /// Creates an empty database for one test and returns its connection string.
    /// </summary>
    public async Task<string> CreateDatabaseAsync()
    {
        Assert.SkipWhen(_container is null, $"{SkipVariable} is set, so no PostgreSQL container runs.");
        await StartOnceAsync(_container);

        var databaseName = $"test_{Guid.CreateVersion7():N}";
        await using var connection = new NpgsqlConnection(_container.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        return new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = databaseName }.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }

        _startLock.Dispose();
    }

    private async Task StartOnceAsync(PostgreSqlContainer container)
    {
        await _startLock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (!_started)
            {
                await container.StartAsync(TestContext.Current.CancellationToken);
                _started = true;
            }
        }
        finally
        {
            _startLock.Release();
        }
    }
}
