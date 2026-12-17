using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Models;
using AgentLedger.CommonTests.Fakes;
using AgentLedger.CommonTests.Workflows;
using AgentLedger.Core.Stores;
using AgentLedger.Hosting.Extensions;
using AgentLedger.Hosting.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace AgentLedger.Core.Tests.Hosting.Services;

// The resumer is internal, so these tests start it the way a host does: as a hosted service.
public class WorkflowResumerTests
{
    private static readonly DateTimeOffset s_startTime = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan s_pollInterval = TimeSpan.FromSeconds(1);

    private readonly FakeTimeProvider _timeProvider = new(s_startTime);
    private readonly StepCounter _counter = new();

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    #region ExecuteAsync

    // An enqueued run waits for a host; the resumer must pick it up and run it to the end, once.
    [Fact]
    public async Task ExecuteAsync_GivenAnEnqueuedRun_ShouldExecuteIt()
    {
        // Arrange
        await using var provider = CreateProvider();
        var runner = provider.GetRequiredService<IWorkflowRunner>();
        var runId = await runner.EnqueueAsync(provider.GetRequiredService<CountingWorkflow>(), 3, TestToken);

        // Act
        await StartHostedServicesAsync(provider);
        var run = await WaitForStatusAsync(runner, runId, RunStatus.Completed);
        await StopHostedServicesAsync(provider);

        // Assert
        run.OutputJson.ShouldBe("6");
        Enumerable.Range(0, 3).Select(_counter.CountOf).ShouldAllBe(count => count == 1);
    }

    // A decision sets the run running again, and nobody else may need to ask about it; the resumer
    // must carry it on to the end.
    [Fact]
    public async Task ExecuteAsync_GivenADecidedRun_ShouldCarryItOn()
    {
        // Arrange
        await using var provider = CreateProvider();
        var runner = provider.GetRequiredService<IWorkflowRunner>();
        var runId = await runner.StartAsync(provider.GetRequiredService<RefundApprovalWorkflow>(), 25m, TestToken);
        await runner.DecideAsync(runId, RefundApprovalWorkflow.ApprovalName, new ApprovalDecision.Approved { DecidedBy = "alice@example.com" }, TestToken);

        // Act
        await StartHostedServicesAsync(provider);
        var run = await WaitForStatusAsync(runner, runId, RunStatus.Completed);
        await StopHostedServicesAsync(provider);

        // Assert
        run.OutputJson.ShouldBe("\"refunded, approved by alice@example.com\"");
        _counter.CountOf(1).ShouldBe(1);
    }

    // An approval nobody decided must end once its deadline passed, even when no caller asks about
    // the run any more.
    [Fact]
    public async Task ExecuteAsync_GivenAWaitingRunPastItsDeadline_ShouldEndItAsExpired()
    {
        // Arrange
        await using var provider = CreateProvider();
        var runner = provider.GetRequiredService<IWorkflowRunner>();
        var runId = await runner.StartAsync(provider.GetRequiredService<RefundApprovalWorkflow>(), 25m, TestToken);
        _timeProvider.Advance(RefundApprovalWorkflow.ExpiresAfter);

        // Act
        await StartHostedServicesAsync(provider);
        var run = await WaitForStatusAsync(runner, runId, RunStatus.Expired);
        await StopHostedServicesAsync(provider);

        // Assert
        run.Error.ShouldNotBeNull().Message.ShouldContain(RefundApprovalWorkflow.ApprovalName);
        _counter.CountOf(1).ShouldBe(0);
    }

    // Runs that fail on every resume, here because no host knows their workflow any more, stay
    // running by design; they must not take every claim, or a newer run would never be executed.
    [Fact]
    public async Task ExecuteAsync_GivenRunsThatFailOnEveryResume_ShouldStillExecuteANewerRun()
    {
        // Arrange
        await using var provider = CreateProvider();
        var journal = provider.GetRequiredService<IJournalStore>();
        var anHourEarlier = s_startTime.AddHours(-1);
        for (var index = 0; index < new ResumerOptions().MaxConcurrentRuns; index++)
        {
            var failingRun = new WorkflowRun
            {
                RunId = Guid.CreateVersion7(anHourEarlier),
                WorkflowName = "retired-workflow",
                InputJson = "1",
                Status = RunStatus.Running,
                CreatedAt = anHourEarlier,
                UpdatedAt = anHourEarlier
            };
            await journal.CreateRunAsync(failingRun, cancellationToken: TestToken);
        }

        var runner = provider.GetRequiredService<IWorkflowRunner>();
        var runId = await runner.EnqueueAsync(provider.GetRequiredService<CountingWorkflow>(), 3, TestToken);

        // Act
        await StartHostedServicesAsync(provider);
        var run = await WaitForStatusAsync(runner, runId, RunStatus.Completed, advanceTheClock: true);
        await StopHostedServicesAsync(provider);

        // Assert
        run.OutputJson.ShouldBe("6");
    }

    // A store that fails for a moment must not stop the resumer; it looks again at its next poll
    // and executes the run then.
    [Fact]
    public async Task ExecuteAsync_WhenAClaimFails_ShouldExecuteTheRunAtTheNextPoll()
    {
        // Arrange
        var journal = new FaultyJournalStore(new InMemoryJournalStore(_timeProvider));
        journal.FailNextClaim();
        await using var provider = CreateProvider(journal);
        var runner = provider.GetRequiredService<IWorkflowRunner>();
        var runId = await runner.EnqueueAsync(provider.GetRequiredService<CountingWorkflow>(), 3, TestToken);

        // Act
        await StartHostedServicesAsync(provider);
        var run = await WaitForStatusAsync(runner, runId, RunStatus.Completed, advanceTheClock: true);
        await StopHostedServicesAsync(provider);

        // Assert
        run.OutputJson.ShouldBe("6");
        Enumerable.Range(0, 3).Select(_counter.CountOf).ShouldAllBe(count => count == 1);
    }

    #endregion

    #region StopAsync

    // A host that stops right after a claim must give the claimed runs back, or no other host could
    // take them over until their leases expired.
    [Fact]
    public async Task StopAsync_RightAfterAClaim_ShouldReleaseTheClaimedRuns()
    {
        // Arrange
        var journal = new FaultyJournalStore(new InMemoryJournalStore(_timeProvider));
        await using var provider = CreateProvider(journal);
        var runner = provider.GetRequiredService<IWorkflowRunner>();
        var runId = await runner.EnqueueAsync(provider.GetRequiredService<CountingWorkflow>(), 3, TestToken);
        var resumer = provider.GetServices<IHostedService>().OfType<BackgroundService>().Single();
        var stopping = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        journal.AfterNextClaim(() =>
        {
            SpinWait.SpinUntil(() => resumer.ExecuteTask is not null, TimeSpan.FromSeconds(10));
            stopping.SetResult(resumer.StopAsync(TestToken));
        });

        // Act
        await resumer.StartAsync(TestToken);
        await (await stopping.Task.WaitAsync(TimeSpan.FromSeconds(10), TestToken)).WaitAsync(TimeSpan.FromSeconds(10), TestToken);

        // Assert
        (await runner.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
        (await journal.TryClaimRunAsync(runId, new LeaseRequest { Owner = "another-host", Duration = TimeSpan.FromSeconds(30) }, TestToken)).ShouldNotBeNull();
    }

    #endregion

    private ServiceProvider CreateProvider(IJournalStore? journal = null)
    {
        var services = new ServiceCollection();
        if (journal is not null)
        {
            // Registered first, so AddAgentLedger keeps it instead of its in-memory store.
            services.AddSingleton(journal);
        }

        services.AddSingleton<TimeProvider>(_timeProvider);
        services.AddSingleton(_counter);
        services.AddSingleton(CrashPlan.Never);
        services.AddAgentLedger();
        services.AddAgentLedgerWorkflow<CountingWorkflow>();
        services.AddAgentLedgerWorkflow<RefundApprovalWorkflow>();
        services.AddAgentLedgerResumer();
        services.Configure<ResumerOptions>(options => options.PollInterval = s_pollInterval);

        return services.BuildServiceProvider(validateScopes: true);
    }

    private static async Task StartHostedServicesAsync(ServiceProvider provider)
    {
        foreach (var service in provider.GetServices<IHostedService>())
        {
            await service.StartAsync(TestToken);
        }
    }

    private static async Task StopHostedServicesAsync(ServiceProvider provider)
    {
        foreach (var service in provider.GetServices<IHostedService>())
        {
            await service.StopAsync(TestToken);
        }
    }

    // The resumer runs in the background, so the test waits for the run in real time, with a limit
    // that fails the test instead of hanging it. A test that needs more than the first look of the
    // resumer moves the fake clock by one poll interval between its checks.
    private async Task<WorkflowRun> WaitForStatusAsync(IWorkflowRunner runner, Guid runId, RunStatus status, bool advanceTheClock = false)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            var run = await runner.GetRunAsync(runId, TestToken);
            if (run?.Status == status)
            {
                return run;
            }

            if (advanceTheClock)
            {
                _timeProvider.Advance(s_pollInterval);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20), TestToken);
        }

        throw new TimeoutException($"Run {runId} did not reach {status} within 10 seconds.");
    }
}
