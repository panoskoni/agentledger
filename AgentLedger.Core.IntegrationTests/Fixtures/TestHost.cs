using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Models;
using AgentLedger.CommonTests.Fakes;
using AgentLedger.CommonTests.Workflows;
using AgentLedger.Core.IntegrationTests.Workflows;
using AgentLedger.Core.Options;
using AgentLedger.EntityFrameworkCore.Extensions;
using AgentLedger.Hosting.Extensions;
using AgentLedger.Hosting.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentLedger.Core.IntegrationTests.Fixtures;

/// <summary>
/// A host in miniature: AgentLedger with the PostgreSQL store, the test workflows and a resumer,
/// registered the way an application registers them.
/// </summary>
public sealed class TestHost : IAsyncDisposable
{
    private readonly ServiceProvider _provider;
    private bool _started;

    private TestHost(ServiceProvider provider)
    {
        _provider = provider;
    }

    public IWorkflowRunner Runner => _provider.GetRequiredService<IWorkflowRunner>();

    public IJournalStore Journal => _provider.GetRequiredService<IJournalStore>();

    /// <summary>
    /// Builds a host on the database and applies the migrations, without starting its resumer.
    /// </summary>
    /// <param name="connectionString">The database the hosts of a test share.</param>
    /// <param name="owner">The name the runner of the host claims runs under.</param>
    /// <param name="log">The execution log the hosts of a test share.</param>
    public static async Task<TestHost> CreateAsync(string connectionString, string owner, LoggingWorkflow.ExecutionLog log)
    {
        var services = new ServiceCollection();
        services.AddSingleton(log);
        services.AddSingleton(new StepCounter());

        // The default lease of 30 seconds, so a slow CI machine cannot let a lease expire under a
        // healthy run; a test that needs a lease to expire claims one of its own.
        services.Configure<WorkflowRunnerOptions>(options => options.Owner = owner);
        services.AddAgentLedger();
        services.AddAgentLedgerPostgreSql(connectionString);
        services.AddAgentLedgerWorkflow<LoggingWorkflow>();
        services.AddAgentLedgerWorkflow<RefundApprovalWorkflow>();

        // A short interval, so the tests do not wait for the resumer.
        services.AddAgentLedgerResumer();
        services.Configure<ResumerOptions>(options =>
        {
            options.PollInterval = TimeSpan.FromMilliseconds(100);
            options.MaxRunsPerPoll = 5;
        });

        var provider = services.BuildServiceProvider(validateScopes: true);
        await provider.MigrateAgentLedgerDatabaseAsync(TestContext.Current.CancellationToken);

        return new TestHost(provider);
    }

    public TWorkflow Workflow<TWorkflow>()
        where TWorkflow : notnull
    {
        return _provider.GetRequiredService<TWorkflow>();
    }

    /// <summary>
    /// Starts the hosted services, among them the resumer.
    /// </summary>
    public async Task StartAsync()
    {
        foreach (var service in _provider.GetServices<IHostedService>())
        {
            await service.StartAsync(TestContext.Current.CancellationToken);
        }

        _started = true;
    }

    /// <summary>
    /// Waits in real time until the run reaches the status, with a limit that fails the test
    /// instead of hanging it.
    /// </summary>
    public async Task<WorkflowRun> WaitForStatusAsync(Guid runId, RunStatus status, TimeSpan limit)
    {
        var deadline = DateTimeOffset.UtcNow + limit;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var run = await Runner.GetRunAsync(runId, TestContext.Current.CancellationToken);
            if (run?.Status == status)
            {
                return run;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        throw new TimeoutException($"Run {runId} did not reach {status} within {limit}.");
    }

    public async ValueTask DisposeAsync()
    {
        if (_started)
        {
            foreach (var service in _provider.GetServices<IHostedService>())
            {
                await service.StopAsync(CancellationToken.None);
            }
        }

        await _provider.DisposeAsync();
    }
}
