using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.IntegrationTests.Fixtures;
using AgentLedger.Core.IntegrationTests.Workflows;

namespace AgentLedger.Core.IntegrationTests.Hosting;

// What issue #4 is done by: hosts that share one database never execute the same run.
public sealed class TwoHostsTests(PostgreSqlFixture fixture)
{
    private const int RunCount = 20;
    private const int StepCount = 4;

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    #region Resumer

    // Two hosts, each with its resumer, take runs from one database at the same time. Every run
    // must complete, and the body of every step of every run must have run exactly once.
    [Fact]
    public async Task Resumers_OnTwoHostsSharingOneDatabase_ShouldExecuteEveryStepExactlyOnce()
    {
        // Arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var log = new LoggingWorkflow.ExecutionLog();
        await using var hostA = await TestHost.CreateAsync(connectionString, "host-a", log);
        await using var hostB = await TestHost.CreateAsync(connectionString, "host-b", log);
        var runIds = new List<Guid>();
        for (var index = 0; index < RunCount; index++)
        {
            runIds.Add(await hostA.Runner.EnqueueAsync(hostA.Workflow<LoggingWorkflow>(), StepCount, TestToken));
        }

        // Act
        await hostA.StartAsync();
        await hostB.StartAsync();
        var runs = new List<WorkflowRun>();
        foreach (var runId in runIds)
        {
            runs.Add(await hostA.WaitForStatusAsync(runId, RunStatus.Completed, TimeSpan.FromSeconds(60)));
        }

        // Assert
        runs.ShouldAllBe(run => run.OutputJson == "10");
        runIds.SelectMany(runId => Enumerable.Range(0, StepCount).Select(step => log.CountOf(runId, step))).ShouldAllBe(count => count == 1);
    }

    // A host that dies in the middle of a run never releases its lease. Once the lease expired,
    // another host must take the run over, replay the step the dead host recorded instead of running
    // it again, finish the run, and the dead host may no longer write.
    [Fact]
    public async Task Resumer_GivenARunOfAHostThatDied_ShouldTakeItOverOnceTheLeaseExpired()
    {
        // Arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var log = new LoggingWorkflow.ExecutionLog();
        await using var host = await TestHost.CreateAsync(connectionString, "host-b", log);
        var runId = await host.Runner.EnqueueAsync(host.Workflow<LoggingWorkflow>(), StepCount, TestToken);
        var deadLease = (await host.Journal.TryClaimRunAsync(runId, new LeaseRequest { Owner = "dead-host", Duration = TimeSpan.FromSeconds(2) }, TestToken)).ShouldNotBeNull();
        var stepOfTheDeadHost = new StepRecord { RunId = runId, Sequence = 0, Name = "step-0", Status = StepStatus.Completed, ResultJson = "1", StartedAt = DateTimeOffset.UtcNow, CompletedAt = DateTimeOffset.UtcNow };
        await host.Journal.AppendStepAsync(stepOfTheDeadHost, deadLease.FencingToken, TestToken);

        // Act
        await host.StartAsync();
        var run = await host.WaitForStatusAsync(runId, RunStatus.Completed, TimeSpan.FromSeconds(30));

        // Assert
        run.OutputJson.ShouldBe("10");
        log.CountOf(runId, 0).ShouldBe(0);
        Enumerable.Range(1, StepCount - 1).Select(step => log.CountOf(runId, step)).ShouldAllBe(count => count == 1);
        var lateStep = new StepRecord { RunId = runId, Sequence = StepCount, Name = "late-step", Status = StepStatus.Completed, StartedAt = DateTimeOffset.UtcNow };
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => host.Journal.AppendStepAsync(lateStep, deadLease.FencingToken, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
    }

    #endregion
}
