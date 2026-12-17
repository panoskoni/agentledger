using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.IntegrationTests.Fixtures;
using AgentLedger.Core.IntegrationTests.Workflows;

namespace AgentLedger.Core.IntegrationTests.Hosting;

// What issues #4 and #20 are done by: hosts that share one database never execute the same run, and one
// request that reaches both of them is one run.
public sealed class TwoHostsTests(PostgreSqlFixture fixture)
{
    private const int RunCount = 20;
    private const int StepCount = 4;

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    #region StartAsync

    // What issue #20 asks for, on the real database: callers on two hosts send one request at the same
    // moment, as retries of a client behind a load balancer do. Every caller gets the id, and the
    // body of every step runs once. Repeated, because a race does not show in one attempt.
    [Fact]
    public async Task StartAsync_OnTwoHostsWithOneRunId_ShouldExecuteEveryStepExactlyOnce()
    {
        // Arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var log = new LoggingWorkflow.ExecutionLog();
        await using var hostA = await TestHost.CreateAsync(connectionString, "host-a", log);
        await using var hostB = await TestHost.CreateAsync(connectionString, "host-b", log);
        TestHost[] hosts = [hostA, hostB];

        for (var round = 0; round < RunCount; round++)
        {
            var runId = Guid.CreateVersion7();
            using var together = new Barrier(participantCount: 8);

            // Act
            var calls = hosts.SelectMany(host => Enumerable.Range(0, 4).Select(caller => Task.Run(() =>
            {
                together.SignalAndWait(TimeSpan.FromSeconds(10), TestToken);

                return caller == 0
                    ? host.Runner.EnqueueAsync(host.Workflow<LoggingWorkflow>(), StepCount, runId, TestToken)
                    : host.Runner.StartAsync(host.Workflow<LoggingWorkflow>(), StepCount, runId, TestToken);
            }, TestToken)));
            var returned = await Task.WhenAll(calls);

            // Assert
            returned.ShouldAllBe(id => id == runId);
            var run = (await hostA.Runner.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
            run.Status.ShouldBe(RunStatus.Completed);
            run.OutputJson.ShouldBe("10");
            Enumerable.Range(0, StepCount).Select(step => log.CountOf(runId, step)).ShouldAllBe(count => count == 1);
        }
    }

    // Two hosts use one id for different work at the same moment. Exactly one of them may win, and the
    // other one must hear that its work was not stored.
    [Fact]
    public async Task EnqueueAsync_OnTwoHostsWithOneRunIdAndDifferentInputs_ShouldStoreOneAndRefuseTheOther()
    {
        // Arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var log = new LoggingWorkflow.ExecutionLog();
        await using var hostA = await TestHost.CreateAsync(connectionString, "host-a", log);
        await using var hostB = await TestHost.CreateAsync(connectionString, "host-b", log);
        var runId = Guid.CreateVersion7();

        // Act
        Task<Guid>[] calls =
        [
            hostA.Runner.EnqueueAsync(hostA.Workflow<LoggingWorkflow>(), 1, runId, TestToken),
            hostB.Runner.EnqueueAsync(hostB.Workflow<LoggingWorkflow>(), 2, runId, TestToken)
        ];
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => Task.WhenAll(calls));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.RunIdConflict);
        var winner = calls.Single(call => call.IsCompletedSuccessfully);
        (await hostA.Runner.GetRunAsync(runId, TestToken)).ShouldNotBeNull().InputJson.ShouldBe(winner == calls[0] ? "1" : "2");
    }

    // A host without a resumer recovers a run by starting it again. While the lease of the dead host is
    // live the run is left alone; after that the start replays what is recorded and does the rest.
    [Fact]
    public async Task StartAsync_GivenTheRunOfAHostThatDied_ShouldContinueItOnceTheLeaseExpired()
    {
        // Arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var log = new LoggingWorkflow.ExecutionLog();
        await using var host = await TestHost.CreateAsync(connectionString, "host-b", log);
        var workflow = host.Workflow<LoggingWorkflow>();
        var runId = await host.Runner.EnqueueAsync(workflow, StepCount, Guid.CreateVersion7(), TestToken);
        var deadLease = (await host.Journal.TryClaimRunAsync(runId, new LeaseRequest { Owner = "dead-host", Duration = TimeSpan.FromSeconds(3) }, TestToken)).ShouldNotBeNull();
        var stepOfTheDeadHost = new StepRecord { RunId = runId, Sequence = 0, Name = "step-0", Status = StepStatus.Completed, ResultJson = "1", StartedAt = DateTimeOffset.UtcNow, CompletedAt = DateTimeOffset.UtcNow };
        await host.Journal.AppendStepAsync(stepOfTheDeadHost, deadLease.FencingToken, TestToken);

        // Act
        await host.Runner.StartAsync(workflow, StepCount, runId, TestToken);
        var whileTheLeaseLives = (await host.Runner.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        await Task.Delay(TimeSpan.FromSeconds(4), TestToken);
        await host.Runner.StartAsync(workflow, StepCount, runId, TestToken);

        // Assert
        whileTheLeaseLives.Status.ShouldBe(RunStatus.Running);
        var run = (await host.Runner.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe("10");
        log.CountOf(runId, 0).ShouldBe(0);
        Enumerable.Range(1, StepCount - 1).Select(step => log.CountOf(runId, step)).ShouldAllBe(count => count == 1);
    }

    #endregion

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
