using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Models;
using AgentLedger.Core.IntegrationTests.Fixtures;
using AgentLedger.EntityFrameworkCore.Extensions;
using AgentLedger.EntityFrameworkCore.Stores;
using AgentLedger.Hosting.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace AgentLedger.Core.IntegrationTests.Extensions;

public sealed class ServiceCollectionExtensionsTests(PostgreSqlFixture fixture)
{
    private static readonly Guid s_runId = Guid.Parse("019c0a00-0000-7000-8000-000000000001");
    private static readonly DateTimeOffset s_now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    #region AddAgentLedgerPostgreSql

    // A mistake in the connection string must stop the start of the host. Found later, it would fail
    // the first request, and a host that only enqueues would look healthy until then.
    [Theory]
    [InlineData("garbage")]
    [InlineData("Host=localhost;Nonsense=1")]
    [InlineData("Host=localhost;Port=abc")]
    [InlineData("Database=agentledger")]
    public void AddAgentLedgerPostgreSql_GivenAMalformedConnectionString_ShouldThrowArgumentException(string connectionString)
    {
        // Act
        var exception = Should.Throw<ArgumentException>(() => new ServiceCollection().AddAgentLedgerPostgreSql(connectionString));

        // Assert
        exception.ParamName.ShouldBe("connectionString");
        exception.InnerException.ShouldNotBeNull();
        exception.Message.ShouldNotContain(connectionString);
    }

    // The check must not refuse what works, such as a cluster with several hosts whose primary server
    // is wanted, because the store writes.
    [Theory]
    [InlineData("Host=localhost;Database=agentledger")]
    [InlineData("Host=node-a,node-b;Database=agentledger;Target Session Attributes=primary")]
    public void AddAgentLedgerPostgreSql_GivenAValidConnectionString_ShouldRegisterTheStore(string connectionString)
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddAgentLedgerPostgreSql(connectionString);

        // Assert
        services.Single(service => service.ServiceType == typeof(IJournalStore)).ImplementationType.ShouldBe(typeof(PostgreSqlJournalStore));
    }

    // A missing connection string usually means that its name in the configuration is wrong.
    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void AddAgentLedgerPostgreSql_GivenNoConnectionString_ShouldThrowArgumentException(string? connectionString)
    {
        // Act & Assert
        Should.Throw<ArgumentException>(() => new ServiceCollection().AddAgentLedgerPostgreSql(connectionString!)).ParamName.ShouldBe("connectionString");
    }

    // A database that is down for a moment must not keep a host from starting: the check of the
    // connection string reads it and connects nowhere.
    [Fact]
    public async Task AddAgentLedgerPostgreSql_GivenADatabaseThatIsDown_ShouldLetTheHostStart()
    {
        // Arrange
        using var host = CreateHost(services => services.AddAgentLedgerPostgreSql("Host=127.0.0.1;Port=1;Database=agentledger"));

        // Act
        await host.StartAsync(TestToken);
        await host.StopAsync(TestToken);

        // Assert
        host.Services.GetRequiredService<IJournalStore>().ShouldBeOfType<PostgreSqlJournalStore>();
    }

    // A host that forgot its data source must fail when it starts, also one without a resumer, which
    // touches the store only with its first request.
    [Fact]
    public async Task AddAgentLedgerPostgreSql_GivenNoDataSource_ShouldFailTheHostStart()
    {
        // Arrange
        using var host = CreateHost(services => services.AddAgentLedgerPostgreSql());

        // Act
        var exception = await Should.ThrowAsync<InvalidOperationException>(() => host.StartAsync(TestToken));

        // Assert
        exception.Message.ShouldContain(nameof(NpgsqlDataSource));
    }

    // A host with its own data source gets its journal through it, the migrations included. The data
    // source counts its connections here, which shows that the store uses this one.
    [Fact]
    public async Task AddAgentLedgerPostgreSql_GivenTheDataSourceOfTheHost_ShouldKeepTheJournalThroughIt()
    {
        // Arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var connections = 0;
        using var host = CreateHost(services =>
        {
            services.AddAgentLedgerPostgreSql();
            services.AddSingleton(_ =>
            {
                var builder = new NpgsqlDataSourceBuilder(connectionString);
                builder.UsePhysicalConnectionInitializer(_ => Interlocked.Increment(ref connections), _ =>
                {
                    Interlocked.Increment(ref connections);
                    return Task.CompletedTask;
                });

                return builder.Build();
            });
        });
        await host.Services.MigrateAgentLedgerDatabaseAsync(TestToken);
        var run = new WorkflowRun { RunId = s_runId, WorkflowName = "counting", InputJson = "1", Status = RunStatus.Running, CreatedAt = s_now, UpdatedAt = s_now };

        // Act
        await host.StartAsync(TestToken);
        var journal = host.Services.GetRequiredService<IJournalStore>();
        await journal.CreateRunAsync(run, cancellationToken: TestToken);
        var stored = await journal.GetRunAsync(s_runId, TestToken);
        await host.StopAsync(TestToken);

        // Assert
        stored.ShouldBe(run);
        connections.ShouldBeGreaterThan(0);
    }

    #endregion

    // A host with AgentLedger and no resumer, and nothing of the configuration of the machine.
    private static IHost CreateHost(Action<IServiceCollection> configure)
    {
        var builder = new HostApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddAgentLedger();
        configure(builder.Services);

        return builder.Build();
    }
}
