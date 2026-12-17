using System.Globalization;
using System.Text.Json;
using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.CommonTests.Fakes;
using AgentLedger.CommonTests.Tools;
using AgentLedger.CommonTests.Workflows;
using AgentLedger.Core.Options;
using AgentLedger.Core.Services;
using AgentLedger.Core.Stores;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace AgentLedger.Core.Tests.Services;

public class WorkflowRunnerTests
{
    private const int StepCount = 5;

    // The response of a model call with every kind of content, as version 0.1.0 recorded it.
    private const string RecordedModelResponse =
        """
        {
          "messages": [
            {
              "role": "assistant",
              "contents": [
                {
                  "$type": "text",
                  "text": "Refund order-1."
                },
                {
                  "$type": "reasoning",
                  "text": "The order is paid."
                },
                {
                  "$type": "functionCall",
                  "name": "refund",
                  "arguments": {
                    "orderId": "order-1",
                    "amount": 25
                  },
                  "informationalOnly": false,
                  "callId": "call-1"
                },
                {
                  "$type": "data",
                  "uri": "data:text/plain;base64,aGk="
                },
                {
                  "$type": "uri",
                  "uri": "https://example.com/a.png",
                  "mediaType": "image/png"
                },
                {
                  "$type": "error",
                  "message": "e",
                  "errorCode": "c"
                },
                {
                  "$type": "usage",
                  "details": {
                    "inputTokenCount": 1
                  }
                }
              ]
            }
          ],
          "responseId": "response-1",
          "modelId": "model-1",
          "createdAt": "2026-12-03T09:00:00+00:00",
          "finishReason": "tool_calls",
          "usage": {
            "inputTokenCount": 12,
            "outputTokenCount": 5
          }
        }
        """;

    private static readonly DateTimeOffset s_startTime = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    // An id that a caller chose and kept, so it can send its request again.
    private static readonly Guid s_chosenRunId = Guid.Parse("019c0a00-0000-7000-8000-000000000001");
    private static readonly WorkflowRunnerOptions s_runnerOptions = new() { Owner = "this-host" };
    private static readonly TimeSpan s_leaseDuration = s_runnerOptions.LeaseDuration;

    private readonly InMemoryJournalStore _journal;
    private readonly FakeTimeProvider _timeProvider = new(s_startTime);

    // The store judges its leases by a clock of its own, as a database does.
    private readonly FakeTimeProvider _storeClock = new(s_startTime);
    private readonly StepCounter _counter = new();
    private readonly DictionaryWorkflowCatalog _catalog = new();

    public WorkflowRunnerTests()
    {
        _journal = new InMemoryJournalStore(_storeClock);
    }

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    // Every step index of a run of the counting workflow, so the crash theory stops at each of them.
    public static TheoryData<int> StepIndexes => [.. Enumerable.Range(0, StepCount)];

    #region Constructor

    // A runner without a host gets no check at startup, so the constructor refuses a blank owner: the
    // store would refuse every claim under it.
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Constructor_GivenABlankOwner_ShouldThrowArgumentException(string owner)
    {
        // Act & Assert
        Should.Throw<ArgumentException>(() => new WorkflowRunner(_journal, _catalog, _timeProvider, options: new WorkflowRunnerOptions { Owner = owner }));
    }

    // Options can be changed after the runner checked them. A lease that became shorter than the
    // heartbeat would end under a healthy run, so the runner must keep the values it checked.
    [Fact]
    public async Task Constructor_GivenOptionsThatChangeLater_ShouldKeepTheCheckedValues()
    {
        // Arrange
        var options = new WorkflowRunnerOptions { Owner = "this-host" };
        var sut = new WorkflowRunner(_journal, _catalog, _timeProvider, options: options);
        await sut.EnqueueAsync(AddCountingWorkflow(), StepCount, TestToken);

        // Act
        options.LeaseDuration = TimeSpan.FromSeconds(1);
        options.Owner = "another-host";
        var lease = (await sut.ClaimRunsAsync(maxCount: 1, TestToken)).ShouldHaveSingleItem();

        // Assert
        lease.Owner.ShouldBe("this-host");
        lease.ExpiresAt.ShouldBe(s_startTime + s_leaseDuration);
    }

    #endregion

    #region StartAsync

    // The basic promise: a workflow that finishes leaves a completed run with its output.
    [Fact]
    public async Task StartAsync_GivenAWorkflowThatFinishes_ShouldStoreTheCompletedRunWithItsOutput()
    {
        // Arrange
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        var sut = CreateRunner();

        // Act
        var runId = await sut.StartAsync(workflow, StepCount, TestToken);

        // Assert
        var run = (await sut.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe("15");
        run.WorkflowName.ShouldBe(CountingWorkflow.WorkflowName);
        (await _journal.GetStepsAsync(runId, TestToken)).Count.ShouldBe(StepCount);
    }

    // A failing workflow is a normal outcome: the caller gets the run id, and the run and the
    // failing step both carry the error.
    [Fact]
    public async Task StartAsync_GivenAStepThatThrows_ShouldStoreTheFailedRunAndStep()
    {
        // Arrange
        var workflow = new DelegateWorkflow<int, int>("failing", async (context, _, token) =>
            await context.StepAsync<int>("charge", _ => throw new InvalidOperationException("The card was declined."), token));
        _catalog.Add(workflow);
        var sut = CreateRunner();

        // Act
        var runId = await sut.StartAsync(workflow, 1, TestToken);

        // Assert
        var run = (await sut.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Failed);
        run.Error.ShouldBe(new RecordedError(typeof(InvalidOperationException).FullName!, "The card was declined."));
        var step = (await _journal.GetStepsAsync(runId, TestToken)).ShouldHaveSingleItem();
        step.Status.ShouldBe(StepStatus.Failed);
    }

    // A host that stops must leave the run resumable, not failed, with the finished steps recorded.
    [Fact]
    public async Task StartAsync_WhenTheHostStops_ShouldLeaveTheRunRunning()
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep: 2);
        var workflow = new CountingWorkflow(_counter, crashPlan);
        _catalog.Add(workflow);
        var sut = CreateRunner();

        // Act
        await Should.ThrowAsync<OperationCanceledException>(() => sut.StartAsync(workflow, StepCount, crashPlan.HostStopping));

        // Assert
        (await _journal.GetRunAsync(workflow.LastRunId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
        (await _journal.GetStepsAsync(workflow.LastRunId, TestToken)).Count.ShouldBe(2);
    }

    // A step whose action ignores its token would keep a stopping host busy, and its side effect
    // would happen after the host was asked to stop. The step that finished while the host stopped
    // must still be recorded, or it would run again on resume.
    [Fact]
    public async Task StartAsync_WhenTheHostStopsBeforeAStep_ShouldNotStartTheStep()
    {
        // Arrange
        using var host = new CancellationTokenSource();
        var runId = Guid.Empty;
        var secondStepRuns = 0;
        var workflow = new DelegateWorkflow<int, int>("stopping", async (context, _, token) =>
        {
            runId = context.RunId;
            await context.StepAsync("first", _ =>
            {
                host.Cancel();
                return Task.FromResult(1);
            }, token);

            // The action ignores its token, so only the check before the step can stop it.
            return await context.StepAsync("second", _ => Task.FromResult(++secondStepRuns), token);
        });
        _catalog.Add(workflow);
        var sut = CreateRunner();

        // Act
        await Should.ThrowAsync<OperationCanceledException>(() => sut.StartAsync(workflow, 1, host.Token));

        // Assert
        secondStepRuns.ShouldBe(0);
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldHaveSingleItem().Name.ShouldBe("first");
    }

    // A stopping host often breaks the calls that still run: a closed socket, a disposed client.
    // Such an error says nothing about the step, so it must not fail the run for good.
    [Fact]
    public async Task StartAsync_WhenAStepFailsWhileTheHostStops_ShouldLeaveTheRunRunningWithoutRecordingTheStep()
    {
        // Arrange
        using var host = new CancellationTokenSource();
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, int>("interrupted", async (context, _, token) =>
        {
            runId = context.RunId;
            return await context.StepAsync<int>("call-tool", _ =>
            {
                host.Cancel();
                throw new IOException("The socket was closed.");
            }, token);
        });
        _catalog.Add(workflow);
        var sut = CreateRunner();

        // Act
        await Should.ThrowAsync<OperationCanceledException>(() => sut.StartAsync(workflow, 1, host.Token));

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldBeEmpty();
    }

    // A workflow that catches everything around a step would turn a stopping host into a finished
    // run with a fallback value, and nobody would ever do the work.
    [Fact]
    public async Task StartAsync_WhenAWorkflowCatchesTheStopOfItsStep_ShouldKeepTheRunRunning()
    {
        // Arrange
        using var host = new CancellationTokenSource();
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, string>("giving-up", async (context, _, token) =>
        {
            runId = context.RunId;
            try
            {
                return await context.StepAsync<string>("call-tool", stepToken =>
                {
                    host.Cancel();
                    stepToken.ThrowIfCancellationRequested();
                    return Task.FromResult("done");
                }, token);
            }
            catch (Exception)
            {
                return "gave up";
            }
        });
        _catalog.Add(workflow);
        var sut = CreateRunner();

        // Act
        await Should.ThrowAsync<OperationCanceledException>(() => sut.StartAsync(workflow, 1, host.Token));

        // Assert
        var run = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Running);
        run.OutputJson.ShouldBeNull();
    }

    // A workflow that looks at its token between two steps returns a partial result when the host
    // stops; stored as completed, the rest of the work would be lost. The resume must do the rest.
    [Fact]
    public async Task StartAsync_WhenAWorkflowReturnsEarlyOnAStop_ShouldKeepTheRunRunningAndFinishItOnResume()
    {
        // Arrange
        using var host = new CancellationTokenSource();
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, int>("batch", async (context, count, token) =>
        {
            runId = context.RunId;
            var processed = 0;
            while (processed < count && !token.IsCancellationRequested)
            {
                var index = processed;
                await context.StepAsync($"item-{index}", _ =>
                {
                    _counter.Increment(index);
                    host.Cancel();
                    return Task.CompletedTask;
                }, token);
                processed++;
            }

            return processed;
        });
        _catalog.Add(workflow);
        var sut = CreateRunner();

        // Act
        await Should.ThrowAsync<OperationCanceledException>(() => sut.StartAsync(workflow, 3, host.Token));
        var afterTheStop = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        var run = await sut.ResumeAsync(runId, TestToken);

        // Assert
        afterTheStop.Status.ShouldBe(RunStatus.Running);
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe("3");
        Enumerable.Range(0, 3).Select(_counter.CountOf).ShouldAllBe(count => count == 1);
    }

    // A workflow that wraps a store failure in an exception of its own must not fail the run for
    // good: the database was gone for a moment, and the workflow did nothing wrong.
    [Fact]
    public async Task StartAsync_WhenAWorkflowWrapsAStoreFailure_ShouldThrowJournalWriteFailedAndKeepTheRunRunning()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.FailNextAppendOf("look-up-order");
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, int>("wrapping", async (context, _, token) =>
        {
            runId = context.RunId;
            try
            {
                return await context.StepAsync("look-up-order", _ => Task.FromResult(1), token);
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException("The order could not be looked up.", exception);
            }
        });
        _catalog.Add(workflow);

        // Act
        var thrown = await Should.ThrowAsync<AgentLedgerException>(() => CreateRunner(journal).StartAsync(workflow, 1, TestToken));

        // Assert
        thrown.ErrorCode.ShouldBe(ErrorCodes.JournalWriteFailed);
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
    }

    // Workflow code can create the exceptions of the library. One that says the run should go on
    // later, such as a lost lease, must not keep the run running: it would come back on every resume,
    // and the resumer would execute the run for ever.
    [Theory]
    [InlineData(ErrorCodes.LeaseLost)]
    [InlineData(ErrorCodes.JournalWriteFailed)]
    public async Task StartAsync_WhenTheWorkflowItselfThrowsALibraryException_ShouldFailTheRun(string errorCode)
    {
        // Arrange
        var workflow = new DelegateWorkflow<int, int>("throwing", async (context, _, token) =>
        {
            await context.StepAsync("look-up-order", _ => Task.FromResult(1), token);
            throw new AgentLedgerException(errorCode, "The workflow made this itself.");
        });
        _catalog.Add(workflow);
        var sut = CreateRunner();

        // Act
        var runId = await sut.StartAsync(workflow, 1, TestToken);

        // Assert
        var run = (await sut.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Failed);
        run.Error.ShouldBe(new RecordedError(typeof(AgentLedgerException).FullName!, "The workflow made this itself."));
        (await _journal.ClaimRunsAsync(RequestOf("a-resumer"), s_startTime.AddDays(1), maxCount: 10, TestToken)).ShouldBeEmpty();
    }

    // The exception of a waiting step only makes a run wait when a step waits. Thrown by the workflow
    // itself there is no approval to decide, so the run would wait for ever.
    [Fact]
    public async Task StartAsync_WhenTheWorkflowItselfThrowsASuspension_ShouldFailTheRun()
    {
        // Arrange
        var workflow = new DelegateWorkflow<int, int>("suspending", (_, _, _) => throw new WorkflowSuspendedException("approve-refund", s_startTime.AddDays(1)));
        _catalog.Add(workflow);
        var sut = CreateRunner();

        // Act
        var runId = await sut.StartAsync(workflow, 1, TestToken);

        // Assert
        (await sut.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Failed);
    }

    // A run that ended must be free at once, so nobody waits for its lease to expire.
    [Fact]
    public async Task StartAsync_WhenTheRunEnds_ShouldReleaseItsLease()
    {
        // Arrange
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        var sut = CreateRunner();

        // Act
        var runId = await sut.StartAsync(workflow, StepCount, TestToken);

        // Assert
        (await _journal.TryClaimRunAsync(runId, RequestOf("another-host"), TestToken)).ShouldNotBeNull();
    }

    // Another host that took the lease over while a step ran owns the run now; this runner must
    // not record the step, and must say why it stopped.
    [Fact]
    public async Task StartAsync_WhenAnotherHostTakesOverTheLease_ShouldThrowLeaseLostWithoutRecordingTheStep()
    {
        // Arrange
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, int>("taken-over", async (context, _, token) =>
        {
            runId = context.RunId;
            return await context.StepAsync("slow-step", async _ =>
            {
                await TakeOverAsync(context.RunId);
                return 1;
            }, token);
        });
        _catalog.Add(workflow);
        var sut = CreateRunner();

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.StartAsync(workflow, 1, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldBeEmpty();
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
    }

    // A step can take longer than a lease; the heartbeat must renew the lease meanwhile, or another
    // host would take the run over while it is healthy.
    [Fact]
    public async Task StartAsync_WhileAStepRuns_ShouldRenewTheLease()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        var stepEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, int>("long-step", async (context, _, token) =>
        {
            runId = context.RunId;
            return await context.StepAsync("wait-for-the-model", _ =>
            {
                stepEntered.SetResult();
                return release.Task;
            }, token);
        });
        _catalog.Add(workflow);
        var start = CreateRunner(journal).StartAsync(workflow, 1, TestToken);
        await stepEntered.Task;

        // Act
        _storeClock.Advance(s_runnerOptions.HeartbeatInterval);
        _timeProvider.Advance(s_runnerOptions.HeartbeatInterval);
        var renewed = await journal.FirstRenewal.WaitAsync(TimeSpan.FromSeconds(30), TestToken);

        // Assert
        renewed.ShouldNotBeNull().ExpiresAt.ShouldBe(s_startTime + s_runnerOptions.HeartbeatInterval + s_runnerOptions.LeaseDuration);
        _storeClock.SetUtcNow(s_startTime + s_leaseDuration);
        (await _journal.TryClaimRunAsync(runId, RequestOf("another-host"), TestToken)).ShouldBeNull();
        release.SetResult(1);
        await start;
    }

    // A renewal that times out can surface as a cancellation that the runner did not ask for; the
    // heartbeat must try again instead of dying, or the lease would expire under a healthy run and
    // the run would end without releasing it.
    [Fact]
    public async Task StartAsync_WhenARenewalTimesOut_ShouldKeepRenewingAndReleaseTheLease()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.FailNextRenewalWith(new TaskCanceledException("The store did not answer in time."));
        var stepEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, int>("long-step", async (context, _, token) =>
        {
            runId = context.RunId;
            return await context.StepAsync("wait-for-the-model", _ =>
            {
                stepEntered.SetResult();
                return release.Task;
            }, token);
        });
        _catalog.Add(workflow);
        var start = CreateRunner(journal).StartAsync(workflow, 1, TestToken);
        await stepEntered.Task;

        // Act
        // One heartbeat at a time, until one renews after the one that timed out.
        for (var heartbeat = 0; heartbeat < 50 && !journal.FirstRenewal.IsCompleted; heartbeat++)
        {
            _timeProvider.Advance(s_runnerOptions.HeartbeatInterval);
            await Task.Delay(TimeSpan.FromMilliseconds(20), TestToken);
        }

        release.SetResult(1);
        await start.WaitAsync(TimeSpan.FromSeconds(30), TestToken);

        // Assert
        journal.FirstRenewal.IsCompleted.ShouldBeTrue();
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Completed);
        (await _journal.TryClaimRunAsync(runId, RequestOf("another-host"), TestToken)).ShouldNotBeNull();
    }

    // A heartbeat that finds the lease taken over must stop the run at once, so this host does not
    // keep calling tools for a run that another host now executes.
    [Fact]
    public async Task StartAsync_WhenTheHeartbeatFindsTheLeaseTakenOver_ShouldStopWithLeaseLost()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        var stepEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, int>("stopped-by-heartbeat", async (context, _, token) =>
        {
            runId = context.RunId;
            return await context.StepAsync("wait-for-the-model", async stepToken =>
            {
                stepEntered.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, stepToken);
                return 1;
            }, token);
        });
        _catalog.Add(workflow);
        var start = CreateRunner(journal).StartAsync(workflow, 1, TestToken);
        await stepEntered.Task;
        await TakeOverAsync(runId);

        // Act
        _timeProvider.Advance(s_runnerOptions.HeartbeatInterval);
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => start.WaitAsync(TimeSpan.FromSeconds(30), TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldBeEmpty();
    }

    // Code inside a step can register a callback on its token that throws; the heartbeat must still
    // stop the run when it finds the lease taken over, instead of dying with the callback.
    [Fact]
    public async Task StartAsync_WhenACancellationCallbackThrows_ShouldStillStopWithLeaseLost()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        var stepEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, int>("throwing-callback", async (context, _, token) =>
        {
            runId = context.RunId;
            return await context.StepAsync("wait-for-the-model", async stepToken =>
            {
                using var registration = stepToken.Register(() => throw new InvalidOperationException("The callback of a client failed."));
                stepEntered.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, stepToken);
                return 1;
            }, token);
        });
        _catalog.Add(workflow);
        var start = CreateRunner(journal).StartAsync(workflow, 1, TestToken);
        await stepEntered.Task;
        await TakeOverAsync(runId);

        // Act
        _timeProvider.Advance(s_runnerOptions.HeartbeatInterval);
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => start.WaitAsync(TimeSpan.FromSeconds(30), TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldBeEmpty();
    }

    // A renewal that hangs says nothing, so the runner must look at its clock and not wait for the
    // answer: the lease ends, another host may take the run, and the step must not go on next to it.
    [Fact]
    public async Task StartAsync_WhenARenewalHangs_ShouldStopTheStepWhenTheLeaseExpires()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.HangRenewals();
        var stepEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runId = Guid.Empty;
        DateTimeOffset? stoppedAt = null;
        var workflow = new DelegateWorkflow<int, int>("long-step", async (context, _, token) =>
        {
            runId = context.RunId;
            return await context.StepAsync("wait-for-the-model", async stepToken =>
            {
                await using var registration = stepToken.Register(() => stoppedAt = _timeProvider.GetUtcNow());
                stepEntered.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, stepToken);
                return 1;
            }, token);
        });
        _catalog.Add(workflow);
        var start = CreateRunner(journal).StartAsync(workflow, 1, TestToken);
        await stepEntered.Task;

        // Act
        await AdvanceUntilAsync(start);
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => start);

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);

        // The clock moves a second at a time and the runner needs a moment to follow, so a loaded
        // machine may be a few seconds late; LeaseKeeperTests checks the exact moment.
        stoppedAt.ShouldNotBeNull().ShouldBeInRange(s_startTime + s_leaseDuration, s_startTime + (s_leaseDuration * 2));
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldBeEmpty();
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
    }

    // A store that answers the start of a run late has used up most of the lease already. The first
    // renewal must come at once, not a whole heartbeat later, when the lease would be over.
    [Fact]
    public async Task StartAsync_WhenTheStoreAnswersLate_ShouldRenewBeforeTheLeaseExpires()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.AfterNextCreation(() => _timeProvider.Advance(TimeSpan.FromSeconds(25)));
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var workflow = new DelegateWorkflow<int, int>("long-step", (context, _, token) => context.StepAsync("wait-for-the-model", _ => release.Task, token));
        _catalog.Add(workflow);

        // Act
        var start = CreateRunner(journal).StartAsync(workflow, 1, TestToken);
        var renewed = await journal.FirstRenewal.WaitAsync(TimeSpan.FromSeconds(10), TestToken);
        release.SetResult(1);
        var runId = await start;

        // Assert
        renewed.ShouldNotBeNull();
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Completed);
    }

    // A store that took longer than the whole lease to answer leaves no lease at all: another host
    // may have claimed the run already, so nothing of it may execute here.
    [Fact]
    public async Task StartAsync_WhenTheStoreAnswersAfterTheLease_ShouldNotExecuteTheWorkflow()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.AfterNextCreation(() => _timeProvider.Advance(s_leaseDuration));
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => CreateRunner(journal).StartAsync(workflow, StepCount, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        workflow.LastRunId.ShouldBe(Guid.Empty);
    }

    // A lease can end between two steps, where no step is cut off. A workflow that looks at its token
    // there, or returns right after a pause of the host, hands back a part of the work; nobody claimed
    // the run yet, so the fencing token alone would let that be stored as the result for good.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartAsync_WhenTheLeaseEndsBetweenSteps_ShouldKeepTheRunRunningForTheNextHost(bool workflowWaitsForItsToken)
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.FailRenewals();
        var runId = Guid.Empty;
        var paused = false;
        var workflow = new DelegateWorkflow<int, int>("batch", async (context, count, token) =>
        {
            runId = context.RunId;
            for (var index = 0; index < count; index++)
            {
                var item = index;
                await context.StepAsync($"item-{item}", _ =>
                {
                    _counter.Increment(item);
                    return Task.CompletedTask;
                }, token);

                if (!paused)
                {
                    paused = true;
                    _timeProvider.Advance(s_leaseDuration);
                    if (workflowWaitsForItsToken)
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, token).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    }

                    return index + 1;
                }
            }

            return count;
        });
        _catalog.Add(workflow);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => CreateRunner(journal).StartAsync(workflow, 3, TestToken));
        var afterTheEnd = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        var run = await CreateRunner().ResumeAsync(runId, TestToken);

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        afterTheEnd.Status.ShouldBe(RunStatus.Running);
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe("3");
        Enumerable.Range(0, 3).Select(_counter.CountOf).ShouldAllBe(count => count == 1);
    }

    // A host that was suspended wakes up with broken connections, and the error of a call arrives
    // before any timer noticed that the lease is over. The error says nothing about the step, so it
    // must not fail the run for good.
    [Fact]
    public async Task StartAsync_WhenAStepFailsAfterTheHostWasSuspended_ShouldThrowLeaseLostWithoutRecordingTheStep()
    {
        // Arrange
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, int>("suspended", async (context, _, token) =>
        {
            runId = context.RunId;
            return await context.StepAsync<int>("call-tool", _ =>
            {
                // Moves the time without firing a timer.
                _timeProvider.AdjustTime(s_startTime.AddHours(8));
                throw new IOException("The connection was reset.");
            }, token);
        });
        _catalog.Add(workflow);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => CreateRunner().StartAsync(workflow, 1, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldBeEmpty();
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
    }

    // A heartbeat longer than half the lease loses the lease to a single late or failed renewal, so
    // the runner must refuse such options at once.
    [Theory]
    [InlineData(30)]
    [InlineData(29)]
    [InlineData(16)]
    public void Constructor_GivenAHeartbeatLongerThanHalfTheLease_ShouldThrowArgumentOutOfRangeException(int heartbeatSeconds)
    {
        // Arrange
        var options = new WorkflowRunnerOptions { LeaseDuration = TimeSpan.FromSeconds(30), HeartbeatInterval = TimeSpan.FromSeconds(heartbeatSeconds) };

        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() => new WorkflowRunner(_journal, _catalog, _timeProvider, NullLogger<WorkflowRunner>.Instance, options));
    }

    // A run that needs a person must be stored as waiting, with its deadline and its request, and
    // must stop before the refund is paid.
    [Fact]
    public async Task StartAsync_GivenAnApprovalStep_ShouldStoreTheRunAsWaitingUntilTheDeadline()
    {
        // Act
        var workflow = await StartRefundAsync();

        // Assert
        var run = (await _journal.GetRunAsync(workflow.LastRunId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Waiting);
        run.WaitUntil.ShouldBe(s_startTime + RefundApprovalWorkflow.ExpiresAfter);
        var approval = (await _journal.GetStepsAsync(workflow.LastRunId, TestToken)).Last();
        approval.Status.ShouldBe(StepStatus.Waiting);
        approval.Request.ShouldBe("Refund 25 EUR for order-1.");
        approval.ResultJson.ShouldBeNull();
        _counter.CountOf(1).ShouldBe(0);
    }

    // A run that no host can find again could never be resumed, so it must not even start.
    [Fact]
    public async Task StartAsync_GivenAnUnregisteredWorkflow_ShouldThrowWorkflowNotRegisteredBeforeRunningIt()
    {
        // Arrange
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        var sut = CreateRunner();

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.StartAsync(workflow, StepCount, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.WorkflowNotRegistered);
        workflow.LastRunId.ShouldBe(Guid.Empty);
    }

    // A name registered for another class would resume the run with other code, and with an input
    // of another type.
    [Fact]
    public async Task StartAsync_GivenANameRegisteredForAnotherClass_ShouldThrowWorkflowNotRegistered()
    {
        // Arrange
        _catalog.Add(new DelegateWorkflow<int, int>(CountingWorkflow.WorkflowName, (_, input, _) => Task.FromResult(input)));
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        var sut = CreateRunner();

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.StartAsync(workflow, StepCount, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.WorkflowNotRegistered);
        workflow.LastRunId.ShouldBe(Guid.Empty);
    }

    // The name is the only way back to the workflow of a run, so an empty name is a caller mistake.
    [Fact]
    public async Task StartAsync_GivenAWorkflowWithoutAName_ShouldThrowArgumentException()
    {
        // Arrange
        var workflow = new DelegateWorkflow<int, int>(" ", (_, input, _) => Task.FromResult(input));
        var sut = CreateRunner();

        // Act & Assert
        await Should.ThrowAsync<ArgumentException>(() => sut.StartAsync(workflow, 1, TestToken));
    }

    // A store that fails for a moment is not a failure of the workflow: the run must stay
    // resumable, and the caller must learn that the store failed.
    [Fact]
    public async Task StartAsync_WhenTheStoreFailsToRecordTheOutcome_ShouldThrowJournalWriteFailedAndKeepTheRunRunning()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.FailNextUpdateTo(RunStatus.Completed);
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        var sut = CreateRunner(journal);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.StartAsync(workflow, StepCount, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.JournalWriteFailed);
        (await _journal.GetRunAsync(workflow.LastRunId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
    }

    // The failure of the store must not replace the failure of the step: nothing is recorded, the
    // run stays running, and a resume runs the step again and records its own outcome.
    [Fact]
    public async Task StartAsync_WhenTheStoreFailsToRecordAFailedStep_ShouldThrowJournalWriteFailedAndKeepTheRunRunning()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.FailNextAppendOf("charge");
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, int>("failing", async (context, _, token) =>
        {
            runId = context.RunId;
            return await context.StepAsync<int>("charge", _ => throw new InvalidOperationException("The card was declined."), token);
        });
        _catalog.Add(workflow);
        var sut = CreateRunner(journal);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.StartAsync(workflow, 1, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.JournalWriteFailed);
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldBeEmpty();
    }

    // The id of the caller is the id of the run, or a caller that lost the answer could not find it.
    [Fact]
    public async Task StartAsync_GivenANewRunId_ShouldExecuteTheRunUnderThatId()
    {
        // Arrange
        var workflow = AddCountingWorkflow();
        var sut = CreateRunner();

        // Act
        var runId = await sut.StartAsync(workflow, StepCount, s_chosenRunId, TestToken);

        // Assert
        runId.ShouldBe(s_chosenRunId);
        workflow.LastRunId.ShouldBe(s_chosenRunId);
        (await sut.GetRunAsync(s_chosenRunId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Completed);
    }

    // The case of issue #20: a caller that did not get the answer sends the same request again. The
    // first run is the answer, whatever became of it, and nothing of it runs a second time. A failed
    // run is not tried again under its id, because its failed steps are recorded for good.
    [Theory]
    [InlineData(RunStatus.Completed)]
    [InlineData(RunStatus.Failed)]
    [InlineData(RunStatus.OutcomeUnknown)]
    [InlineData(RunStatus.Waiting)]
    [InlineData(RunStatus.Expired)]
    public async Task StartAsync_GivenARunThatHasNothingToExecute_ShouldReturnItsIdAndLeaveItAsItIs(RunStatus status)
    {
        // Arrange
        var workflow = AddCountingWorkflow();
        var stored = CreateStoredRun(StepCount.ToString(CultureInfo.InvariantCulture)) with { Status = status, WaitUntil = status is RunStatus.Waiting ? s_startTime.AddDays(1) : null };
        await _journal.CreateRunAsync(stored, cancellationToken: TestToken);

        // Act
        var runId = await CreateRunner().StartAsync(workflow, StepCount, s_chosenRunId, TestToken);

        // Assert
        runId.ShouldBe(s_chosenRunId);
        workflow.LastRunId.ShouldBe(Guid.Empty);
        (await _journal.GetRunAsync(s_chosenRunId, TestToken)).ShouldBe(stored);
    }

    // An approval that nobody decided in time has ended, so a start that meets it ends the run as a
    // resume does, instead of reporting a run that waits for a decision nobody can give any more.
    [Fact]
    public async Task StartAsync_GivenAWaitingRunAfterItsDeadline_ShouldEndItAsExpired()
    {
        // Arrange
        var workflow = new RefundApprovalWorkflow(_counter);
        _catalog.Add(workflow);
        var sut = CreateRunner();
        await sut.StartAsync(workflow, 25m, s_chosenRunId, TestToken);
        _timeProvider.Advance(RefundApprovalWorkflow.ExpiresAfter);

        // Act
        await sut.StartAsync(workflow, 25m, s_chosenRunId, TestToken);

        // Assert
        (await sut.GetRunAsync(s_chosenRunId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Expired);
        _counter.CountOf(0).ShouldBe(1);
        _counter.CountOf(1).ShouldBe(0);
    }

    // A caller without a resumer starts the run again after its host crashed. The start must finish
    // the work after the last recorded step, not only report a run that nobody executes.
    [Fact]
    public async Task StartAsync_GivenTheRunOfACrashedHost_ShouldContinueAfterItsLastStep()
    {
        // Arrange
        var workflow = AddCountingWorkflow();
        await StoreRunOfAnotherHostAsync();
        _storeClock.Advance(s_leaseDuration);
        var sut = CreateRunner();

        // Act
        await sut.StartAsync(workflow, StepCount, s_chosenRunId, TestToken);

        // Assert
        var run = (await sut.GetRunAsync(s_chosenRunId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe("15");
        _counter.CountOf(0).ShouldBe(0);
        Enumerable.Range(1, StepCount - 1).Select(_counter.CountOf).ShouldAllBe(count => count == 1);
    }

    // The first start still executes on another host, or that host crashed a moment ago and its lease
    // is live. Sending a request again is no mistake, so the caller gets the id and no error, and
    // the run is left to the host that holds it.
    [Fact]
    public async Task StartAsync_GivenARunUnderTheLeaseOfAnotherHost_ShouldReturnItsIdWithoutExecutingIt()
    {
        // Arrange
        var workflow = AddCountingWorkflow();
        await StoreRunOfAnotherHostAsync();

        // Act
        var runId = await CreateRunner().StartAsync(workflow, StepCount, s_chosenRunId, TestToken);

        // Assert
        runId.ShouldBe(s_chosenRunId);
        workflow.LastRunId.ShouldBe(Guid.Empty);
        (await _journal.GetRunAsync(s_chosenRunId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
        (await _journal.TryClaimRunAsync(s_chosenRunId, RequestOf("a-third-host"), TestToken)).ShouldBeNull();
    }

    // A run that was only enqueued is free, so a start under the same id executes it at once.
    [Fact]
    public async Task StartAsync_GivenAnEnqueuedRun_ShouldExecuteIt()
    {
        // Arrange
        var workflow = AddCountingWorkflow();
        var sut = CreateRunner();
        await sut.EnqueueAsync(workflow, StepCount, s_chosenRunId, TestToken);

        // Act
        await sut.StartAsync(workflow, StepCount, s_chosenRunId, TestToken);

        // Assert
        (await sut.GetRunAsync(s_chosenRunId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Completed);
        Enumerable.Range(0, StepCount).Select(_counter.CountOf).ShouldAllBe(count => count == 1);
    }

    // The client gave up waiting and sends its request again while this runner still works on it. The
    // step must not run twice, and the second call returns at once with the id of the running run.
    [Fact]
    public async Task StartAsync_WhileThisRunnerExecutesTheRun_ShouldReturnItsIdWithoutWaiting()
    {
        // Arrange
        var (start, release, executions) = AddBlockingWorkflow();
        var sut = CreateRunner();
        var first = sut.StartAsync(start.Workflow, 1, s_chosenRunId, TestToken);
        await start.Entered.WaitAsync(TimeSpan.FromSeconds(30), TestToken);

        // Act
        var second = await sut.StartAsync(start.Workflow, 1, s_chosenRunId, TestToken);
        var whileItRuns = await sut.GetRunAsync(s_chosenRunId, TestToken);
        release.SetResult(1);

        // Assert
        second.ShouldBe(s_chosenRunId);
        whileItRuns.ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
        (await first).ShouldBe(s_chosenRunId);
        executions().ShouldBe(1);
    }

    // Two callers of one runner start the run at the same moment and the first one fails to create
    // it. The second one got an id already, so the run must exist; nobody executes it, which the
    // documentation says, until a resumer or the next call does.
    [Fact]
    public async Task StartAsync_WhenTheFirstOfTwoCallersFails_ShouldKeepTheRunForTheNextCall()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        var workflow = AddCountingWorkflow();
        var sut = CreateRunner(journal);
        Task<Guid>? second = null;
        journal.BeforeNextCreation(() =>
        {
            second = sut.StartAsync(workflow, StepCount, s_chosenRunId, TestToken);
            throw new TimeoutException("The database did not answer.");
        });

        // Act
        await Should.ThrowAsync<TimeoutException>(() => sut.StartAsync(workflow, StepCount, s_chosenRunId, TestToken));
        var returned = await second.ShouldNotBeNull();
        var afterTheFailure = await sut.GetRunAsync(s_chosenRunId, TestToken);
        await sut.StartAsync(workflow, StepCount, s_chosenRunId, TestToken);

        // Assert
        returned.ShouldBe(s_chosenRunId);
        afterTheFailure.ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
        (await sut.GetRunAsync(s_chosenRunId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Completed);
        Enumerable.Range(0, StepCount).Select(_counter.CountOf).ShouldAllBe(count => count == 1);
    }

    // Another host can create the run between the look of this runner and its own creation. The run
    // exists once, and this runner goes on with it when nobody holds it.
    [Fact]
    public async Task StartAsync_WhenAnotherHostCreatesTheRunFirst_ShouldExecuteThatRunOnce()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        var workflow = AddCountingWorkflow();
        var sut = CreateRunner(journal);
        Task<Guid>? other = null;
        journal.BeforeNextCreation(() => other = CreateRunner().EnqueueAsync(workflow, StepCount, s_chosenRunId, TestToken));

        // Act
        await sut.StartAsync(workflow, StepCount, s_chosenRunId, TestToken);

        // Assert
        (await other.ShouldNotBeNull()).ShouldBe(s_chosenRunId);
        (await sut.GetRunAsync(s_chosenRunId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Completed);
        Enumerable.Range(0, StepCount).Select(_counter.CountOf).ShouldAllBe(count => count == 1);
    }

    // The same id for other work is a mistake of the caller. Returning the first run would let it
    // believe that its new order was handled, so it must hear of it, and the first run must not change.
    [Theory]
    [InlineData(CountingWorkflow.WorkflowName, "4")]
    [InlineData("another-workflow", "5")]
    public async Task StartAsync_GivenTheIdOfAnotherRequest_ShouldThrowRunIdConflictAndLeaveTheRunAsItIs(string workflowName, string inputJson)
    {
        // Arrange
        var workflow = AddCountingWorkflow();
        var stored = CreateStoredRun(inputJson) with { WorkflowName = workflowName };
        await _journal.CreateRunAsync(stored, cancellationToken: TestToken);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => CreateRunner().StartAsync(workflow, StepCount, s_chosenRunId, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.RunIdConflict);
        workflow.LastRunId.ShouldBe(Guid.Empty);
        (await _journal.GetRunAsync(s_chosenRunId, TestToken)).ShouldBe(stored);
        (await _journal.TryClaimRunAsync(s_chosenRunId, RequestOf("another-host"), TestToken)).ShouldNotBeNull().FencingToken.ShouldBe(1);
    }

    // The same mistake while the first run executes in this runner: the second caller must not get the
    // id of a run that does other work.
    [Fact]
    public async Task StartAsync_WhileThisRunnerExecutesTheRunOfAnotherRequest_ShouldThrowRunIdConflict()
    {
        // Arrange
        var (start, release, _) = AddBlockingWorkflow();
        var sut = CreateRunner();
        var first = sut.StartAsync(start.Workflow, 1, s_chosenRunId, TestToken);
        await start.Entered.WaitAsync(TimeSpan.FromSeconds(30), TestToken);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.StartAsync(start.Workflow, 2, s_chosenRunId, TestToken));
        release.SetResult(1);
        await first;

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.RunIdConflict);
    }

    // An empty id is a variable nobody set. Every caller that makes this mistake would share one run.
    [Fact]
    public async Task StartAsync_GivenAnEmptyRunId_ShouldThrowArgumentException()
    {
        // Arrange
        var workflow = AddCountingWorkflow();

        // Act & Assert
        (await Should.ThrowAsync<ArgumentException>(() => CreateRunner().StartAsync(workflow, StepCount, Guid.Empty, TestToken))).ParamName.ShouldBe("runId");
        workflow.LastRunId.ShouldBe(Guid.Empty);
    }

    // A run whose input cannot be read back could execute once and never resume, so every way to start
    // one must refuse it before anything is stored.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task StartAsync_GivenAnInputThatCannotBeReadBack_ShouldStoreNothing(bool enqueue, bool withItsOwnId)
    {
        // Arrange
        var executions = 0;
        var workflow = new DelegateWorkflow<IReceipt, int>("by-interface", (_, _, _) => Task.FromResult(++executions));
        _catalog.Add(workflow);
        var journal = Substitute.For<IJournalStore>();
        var sut = CreateRunner(journal);
        var input = new Receipt("payment-1");

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => (enqueue, withItsOwnId) switch
        {
            (true, true) => sut.EnqueueAsync(workflow, input, s_chosenRunId, TestToken),
            (true, false) => sut.EnqueueAsync(workflow, input, TestToken),
            (false, true) => sut.StartAsync(workflow, input, s_chosenRunId, TestToken),
            (false, false) => sut.StartAsync(workflow, input, TestToken)
        });

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        executions.ShouldBe(0);
        journal.ReceivedCalls().ShouldBeEmpty();
    }

    // These inputs read back without an error, but empty: a refund of 45.50 for an order would run as a
    // refund of 0 for nobody and complete. Nothing has happened yet, so the caller gets the mistake.
    [Theory]
    [InlineData("tuple")]
    [InlineData("field")]
    [InlineData("private setter")]
    [InlineData("collection without a setter")]
    public async Task StartAsync_GivenAnInputThatLosesValuesInJson_ShouldStoreNothing(string input)
    {
        // Act & Assert
        await (input switch
        {
            "tuple" => ShouldStoreNothingAsync(("payment-1", 45.5m)),
            "field" => ShouldStoreNothingAsync(new ReceiptWithAField { PaymentId = "payment-1" }),
            "private setter" => ShouldStoreNothingAsync(ReceiptWithAPrivateSetter.Create("payment-1")),
            _ => ShouldStoreNothingAsync(new ReceiptWithoutASetterForItsLines { Lines = { "shirt" } })
        });
    }

    // A computed property is recorded and not read back, and one that follows the clock even differs at
    // every read. Neither is a loss, so such an input starts as before.
    [Fact]
    public async Task StartAsync_GivenAnInputWithComputedProperties_ShouldExecuteTheRun()
    {
        // Arrange
        var workflow = new DelegateWorkflow<TimedOrder, string>("timed-order", (_, input, _) => Task.FromResult(input.OrderId));
        _catalog.Add(workflow);
        var sut = CreateRunner();

        // Act
        var runId = await sut.StartAsync(workflow, new TimedOrder("order-1", s_startTime), TestToken);

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().OutputJson.ShouldBe("\"order-1\"");
    }

    // The workflow must see the same input on its first execution as on a resume, or it could take
    // another branch after a crash.
    [Fact]
    public async Task StartAsync_GivenALooseInput_ShouldGiveTheWorkflowWhatAResumeReads()
    {
        // Arrange
        var workflow = new DelegateWorkflow<object, string>("loose", (_, input, _) => Task.FromResult(input.GetType().Name));
        _catalog.Add(workflow);
        var sut = CreateRunner();

        // Act
        var startedId = await sut.StartAsync(workflow, 42, TestToken);
        var resumed = await sut.ResumeAsync(await sut.EnqueueAsync(workflow, 42, TestToken), TestToken);

        // Assert
        (await _journal.GetRunAsync(startedId, TestToken)).ShouldNotBeNull().OutputJson.ShouldBe(resumed.OutputJson);
        resumed.OutputJson.ShouldBe(JsonSerializer.Serialize(nameof(JsonElement)));
    }

    #endregion

    #region EnqueueAsync

    // A caller that only stores a run must get its id at once, and nothing of the workflow may run
    // until a resumer or a resume picks the run up.
    [Fact]
    public async Task EnqueueAsync_GivenARegisteredWorkflow_ShouldStoreTheRunWithoutExecutingIt()
    {
        // Arrange
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        var sut = CreateRunner();

        // Act
        var runId = await sut.EnqueueAsync(workflow, StepCount, TestToken);

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
        workflow.LastRunId.ShouldBe(Guid.Empty);
        (await _journal.ClaimRunsAsync(RequestOf("a-resumer"), s_startTime, maxCount: 10, TestToken)).ShouldHaveSingleItem().RunId.ShouldBe(runId);
    }

    // An enqueued run is a run like any other: a resume executes it from the first step.
    [Fact]
    public async Task EnqueueAsync_ThenResumeAsync_ShouldExecuteTheRun()
    {
        // Arrange
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        var sut = CreateRunner();
        var runId = await sut.EnqueueAsync(workflow, StepCount, TestToken);

        // Act
        var run = await sut.ResumeAsync(runId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        Enumerable.Range(0, StepCount).Select(_counter.CountOf).ShouldAllBe(count => count == 1);
    }

    // A broker can deliver a message twice, and a client can send its request again. The second call
    // must get the first run, or the order would be handled twice.
    [Fact]
    public async Task EnqueueAsync_GivenTheSameRequestTwice_ShouldStoreOneRun()
    {
        // Arrange
        var workflow = AddCountingWorkflow();
        var sut = CreateRunner();
        var first = await sut.EnqueueAsync(workflow, StepCount, s_chosenRunId, TestToken);
        var stored = await sut.GetRunAsync(s_chosenRunId, TestToken);
        _timeProvider.Advance(TimeSpan.FromMinutes(1));

        // Act
        var second = await sut.EnqueueAsync(workflow, StepCount, s_chosenRunId, TestToken);

        // Assert
        first.ShouldBe(s_chosenRunId);
        second.ShouldBe(s_chosenRunId);
        (await sut.GetRunAsync(s_chosenRunId, TestToken)).ShouldBe(stored);
        (await sut.ClaimRunsAsync(maxCount: 10, TestToken)).ShouldHaveSingleItem();
    }

    // The worst moment for a lost answer: the database stored the run and the connection broke. The
    // caller cannot know, so it sends the request again and must find the run it has already.
    [Fact]
    public async Task EnqueueAsync_WhenTheAnswerOfTheStoreWasLost_ShouldReturnTheRunOnTheNextCall()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.AfterNextCreation(() => throw new TimeoutException("The database did not answer."));
        var workflow = AddCountingWorkflow();
        var sut = CreateRunner(journal);
        await Should.ThrowAsync<TimeoutException>(() => sut.EnqueueAsync(workflow, StepCount, s_chosenRunId, TestToken));

        // Act
        var runId = await sut.EnqueueAsync(workflow, StepCount, s_chosenRunId, TestToken);

        // Assert
        runId.ShouldBe(s_chosenRunId);
        (await sut.ClaimRunsAsync(maxCount: 10, TestToken)).ShouldHaveSingleItem();
    }

    // A release can declare the properties of the input in another order, or a serializer can write a
    // number with more digits. That is still the same request, and refusing it would stop a retry.
    [Fact]
    public async Task EnqueueAsync_GivenTheSameInputWrittenInAnotherWay_ShouldReturnTheFirstRun()
    {
        // Arrange
        var workflow = AddPaymentWorkflow();
        var stored = CreateStoredRun("""{"Amount":25.00,"OrderId":"order-1"}""") with { WorkflowName = workflow.Name };
        await _journal.CreateRunAsync(stored, cancellationToken: TestToken);

        // Act
        var runId = await CreateRunner().EnqueueAsync(workflow, new PaymentRequest("order-1", 25m), s_chosenRunId, TestToken);

        // Assert
        runId.ShouldBe(s_chosenRunId);
    }

    // Other input is other work, also when only one value differs or the input has a property that the
    // first one did not have: nobody can tell whether the old run would do what is asked now.
    [Theory]
    [InlineData("""{"OrderId":"order-1","Amount":30}""")]
    [InlineData("""{"OrderId":"order-1"}""")]
    public async Task EnqueueAsync_GivenTheIdOfARunWithAnotherInput_ShouldThrowRunIdConflict(string storedInputJson)
    {
        // Arrange
        var workflow = AddPaymentWorkflow();
        var stored = CreateStoredRun(storedInputJson) with { WorkflowName = workflow.Name };
        await _journal.CreateRunAsync(stored, cancellationToken: TestToken);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => CreateRunner().EnqueueAsync(workflow, new PaymentRequest("order-1", 25m), s_chosenRunId, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.RunIdConflict);
        exception.Message.ShouldNotContain("order-1");
        (await _journal.GetRunAsync(s_chosenRunId, TestToken)).ShouldBe(stored);
    }

    // The id counts for the whole store, so the run of another workflow with an equal input is no match.
    [Fact]
    public async Task EnqueueAsync_GivenTheIdOfARunOfAnotherWorkflow_ShouldThrowRunIdConflict()
    {
        // Arrange
        var workflow = AddCountingWorkflow();
        var other = new DelegateWorkflow<int, int>("another-workflow", (_, input, _) => Task.FromResult(input));
        _catalog.Add(other);
        var sut = CreateRunner();
        await sut.EnqueueAsync(other, StepCount, s_chosenRunId, TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.EnqueueAsync(workflow, StepCount, s_chosenRunId, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.RunIdConflict);
    }

    // Same rule as for a start: an empty id is a variable nobody set.
    [Fact]
    public async Task EnqueueAsync_GivenAnEmptyRunId_ShouldThrowArgumentException()
    {
        // Arrange
        var workflow = AddCountingWorkflow();

        // Act & Assert
        (await Should.ThrowAsync<ArgumentException>(() => CreateRunner().EnqueueAsync(workflow, StepCount, Guid.Empty, TestToken))).ParamName.ShouldBe("runId");
        (await _journal.GetRunAsync(Guid.Empty, TestToken)).ShouldBeNull();
    }

    // A run that no host can find again could never be resumed, so it must not be stored either.
    [Fact]
    public async Task EnqueueAsync_GivenAnUnregisteredWorkflow_ShouldThrowWorkflowNotRegistered()
    {
        // Arrange
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        var sut = CreateRunner();

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.EnqueueAsync(workflow, StepCount, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.WorkflowNotRegistered);
        (await _journal.ClaimRunsAsync(RequestOf("a-resumer"), s_startTime, maxCount: 10, TestToken)).ShouldBeEmpty();
    }

    #endregion

    #region ResumeAsync

    // The core promise of the library: whichever step the host stops at, before its body runs, the
    // resumed run finishes with the right output, and the body of every step ran exactly once. A
    // stop between a body and its record is the case of ResumeAsync_GivenAStepWhoseRecordWasLost.
    [Theory]
    [MemberData(nameof(StepIndexes))]
    public async Task ResumeAsync_GivenAStopAtTheStartOfEachStep_ShouldRunEveryStepExactlyOnce(int crashBeforeStep)
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep);
        var workflow = new CountingWorkflow(_counter, crashPlan);
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => CreateRunner().StartAsync(workflow, StepCount, crashPlan.HostStopping));

        // Act
        var run = await CreateRunner().ResumeAsync(workflow.LastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe("15");
        Enumerable.Range(0, StepCount).Select(_counter.CountOf).ShouldAllBe(count => count == 1);
    }

    // Resuming a finished run must not run anything again.
    [Fact]
    public async Task ResumeAsync_GivenACompletedRun_ShouldReturnItWithoutRunningAnyStep()
    {
        // Arrange
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        var sut = CreateRunner();
        var runId = await sut.StartAsync(workflow, StepCount, TestToken);

        // Act
        var run = await sut.ResumeAsync(runId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        Enumerable.Range(0, StepCount).Select(_counter.CountOf).ShouldAllBe(count => count == 1);
    }

    // Two callers that execute one run at once would both run its next step, so the runner must
    // refuse the second caller while the first one is still inside a step.
    [Fact]
    public async Task ResumeAsync_WhileTheRunIsStillExecuting_ShouldThrowRunAlreadyActive()
    {
        // Arrange
        var stepEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runId = Guid.Empty;
        var calls = 0;
        var workflow = new DelegateWorkflow<int, int>("slow", async (context, _, token) =>
        {
            runId = context.RunId;
            return await context.StepAsync("wait-for-approval", _ =>
            {
                calls++;
                stepEntered.SetResult();
                return release.Task;
            }, token);
        });
        _catalog.Add(workflow);
        var sut = CreateRunner();
        var start = sut.StartAsync(workflow, 1, TestToken);
        await stepEntered.Task;

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.ResumeAsync(runId, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.RunAlreadyActive);
        release.SetResult(1);
        await start;
        calls.ShouldBe(1);
        (await sut.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Completed);
    }

    // A run that another host executes under a live lease must not be executed here as well.
    [Fact]
    public async Task ResumeAsync_GivenARunUnderTheLeaseOfAnotherHost_ShouldThrowRunAlreadyActive()
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep: 2);
        var workflow = new CountingWorkflow(_counter, crashPlan);
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => CreateRunner().StartAsync(workflow, StepCount, crashPlan.HostStopping));
        await _journal.TryClaimRunAsync(workflow.LastRunId, RequestOf("another-host"), TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => CreateRunner().ResumeAsync(workflow.LastRunId, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.RunAlreadyActive);
        _counter.CountOf(2).ShouldBe(0);
    }

    // Before the deadline a waiting run has nothing to execute: it waits on, and nothing runs again.
    [Fact]
    public async Task ResumeAsync_GivenAWaitingRunBeforeItsDeadline_ShouldLeaveItWaiting()
    {
        // Arrange
        var workflow = await StartRefundAsync();
        _timeProvider.Advance(TimeSpan.FromHours(1));

        // Act
        var run = await CreateRunner().ResumeAsync(workflow.LastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Waiting);
        _counter.CountOf(0).ShouldBe(1);
    }

    // The case of issue #4: an approval without a decision before its deadline ends the run with a
    // clear status, and the refund is never paid.
    [Fact]
    public async Task ResumeAsync_GivenAWaitingRunAfterItsDeadline_ShouldEndItAsExpired()
    {
        // Arrange
        var workflow = await StartRefundAsync();
        _timeProvider.Advance(RefundApprovalWorkflow.ExpiresAfter);

        // Act
        var run = await CreateRunner().ResumeAsync(workflow.LastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Expired);
        run.Error.ShouldNotBeNull().Message.ShouldContain(RefundApprovalWorkflow.ApprovalName);
        (await _journal.GetStepsAsync(workflow.LastRunId, TestToken)).Last().Status.ShouldBe(StepStatus.Expired);
        _counter.CountOf(1).ShouldBe(0);
    }

    // A run that still reads as waiting after its approval got a decision in time, because only the
    // state of the run was not stored, must go on with the decision instead of expiring.
    [Fact]
    public async Task ResumeAsync_GivenAWaitingRunWhoseApprovalWasDecided_ShouldGoOnInsteadOfExpiring()
    {
        // Arrange
        var workflow = await StartRefundAsync();
        var sut = CreateRunner();
        var waiting = (await sut.GetRunAsync(workflow.LastRunId, TestToken)).ShouldNotBeNull();
        await sut.DecideAsync(workflow.LastRunId, RefundApprovalWorkflow.ApprovalName, new ApprovalDecision.Approved { DecidedBy = "alice@example.com" }, TestToken);
        var lease = (await _journal.TryClaimRunAsync(workflow.LastRunId, RequestOf("repair"), TestToken)).ShouldNotBeNull();
        await _journal.UpdateRunAsync(waiting, lease.FencingToken, TestToken);
        await _journal.ReleaseLeaseAsync(lease, TestToken);
        _timeProvider.Advance(RefundApprovalWorkflow.ExpiresAfter);

        // Act
        var run = await sut.ResumeAsync(workflow.LastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize("refunded, approved by alice@example.com"));
        _counter.CountOf(1).ShouldBe(1);
    }

    // An unknown id is a caller mistake and must say so, instead of looking like an empty run.
    [Fact]
    public async Task ResumeAsync_GivenAnUnknownRun_ShouldThrowRunNotFound()
    {
        // Arrange
        var sut = CreateRunner();

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.ResumeAsync(Guid.CreateVersion7(), TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.RunNotFound);
    }

    // An input that no longer fits its type must fail with its own code, not wrapped in an exception
    // of the reflection call, so a caller can match on the code.
    [Fact]
    public async Task ResumeAsync_GivenAnUnreadableInput_ShouldThrowStepResultUnreadable()
    {
        // Arrange
        var runId = Guid.CreateVersion7(s_startTime);
        await _journal.CreateRunAsync(new WorkflowRun { RunId = runId, WorkflowName = CountingWorkflow.WorkflowName, InputJson = "\"five\"", Status = RunStatus.Running, CreatedAt = s_startTime, UpdatedAt = s_startTime }, cancellationToken: TestToken);
        _catalog.Add(new CountingWorkflow(_counter, CrashPlan.Never));

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => CreateRunner().ResumeAsync(runId, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
    }

    // The steps of an unfinished run as version 0.1.0 recorded them, one of every kind. An upgrade must
    // replay all of them with their values; nothing that ran before may run again.
    [Fact]
    public async Task ResumeAsync_GivenAJournalOfVersion010_ShouldReplayEveryStepWithItsValue()
    {
        // Arrange
        var runId = Guid.CreateVersion7(s_startTime);
        await _journal.CreateRunAsync(new WorkflowRun { RunId = runId, WorkflowName = "refunding", InputJson = """{"OrderId":"order-1","Amount":25.00}""", Status = RunStatus.Running, CreatedAt = s_startTime, UpdatedAt = s_startTime }, cancellationToken: TestToken);
        (string Name, string ResultJson)[] recorded =
        [
            ("look-up-charge", """{"PaymentId":"payment-1","OrderId":"order-1","Amount":25.00,"IdempotencyKey":"key-1"}"""),
            ("send-mail", "null"),
            ("count-items", """{"A":1}"""),
            ("agentledger:utc-now", "\"2026-12-03T09:00:00.1234567+00:00\""),
            ("agentledger:new-id", "\"01a284a7-c5d8-70ce-83d5-4aa27dd1735a\""),
            ("ask-for-nothing", """{"messages":[]}"""),
            ("read-request", RecordedModelResponse),
            ("approve-refund", """{"$decision":"approved","DecidedBy":"alice@example.com","Comment":"Fine."}"""),
            ("charge-card", """{"PaymentId":"payment-2","OrderId":"order-1","Amount":25.00,"IdempotencyKey":"key-2"}""")
        ];
        for (var index = 0; index < recorded.Length; index++)
        {
            await _journal.AppendStepAsync(new StepRecord { RunId = runId, Sequence = index, Name = recorded[index].Name, Status = StepStatus.Completed, ResultJson = recorded[index].ResultJson, StartedAt = s_startTime, CompletedAt = s_startTime }, fencingToken: 0, TestToken);
        }

        var executed = 0;
        var chatClient = new FakeChatClient();
        var tool = new FakePaymentTool(ToolPolicy.NeverRetried);
        var values = new List<object?>();
        _catalog.Add(new DelegateWorkflow<PaymentRequest, string>("refunding", async (context, input, token) =>
        {
            values.Add(input);
            values.Add(await context.StepAsync("look-up-charge", _ => Task.FromResult(new PaymentReceipt($"{++executed}", "", 0, "")), token));
            await context.StepAsync("send-mail", _ =>
            {
                executed++;
                return Task.CompletedTask;
            }, token);
            values.Add((await context.StepAsync<object>("count-items", _ => Task.FromResult<object>(++executed), token)).ToString());
            values.Add(await context.GetUtcNowAsync(token));
            values.Add(await context.NewIdAsync(token));
            values.Add((await context.CallModelAsync("ask-for-nothing", chatClient, [], cancellationToken: token)).Messages.Count);
            var response = await context.CallModelAsync("read-request", chatClient, [], cancellationToken: token);
            values.Add(string.Join(' ', response.Messages.Single().Contents.Select(content => content.GetType().Name)));
            values.Add(response.Usage?.InputTokenCount);
            values.Add(await context.WaitForApprovalAsync("approve-refund", "Refund?", TimeSpan.FromDays(1), token));
            values.Add(await context.CallToolAsync(tool, input, token));

            return "refunded";
        }));

        // Act
        var run = await CreateRunner().ResumeAsync(runId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        values.ShouldBe(
        [
            new PaymentRequest("order-1", 25.00m),
            new PaymentReceipt("payment-1", "order-1", 25.00m, "key-1"),
            """{"A":1}""",
            new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero).AddTicks(1234567),
            Guid.Parse("01a284a7-c5d8-70ce-83d5-4aa27dd1735a"),
            0,
            "TextContent TextReasoningContent FunctionCallContent DataContent UriContent ErrorContent UsageContent",
            12L,
            new ApprovalDecision.Approved { DecidedBy = "alice@example.com", Comment = "Fine." },
            new PaymentReceipt("payment-2", "order-1", 25.00m, "key-2")
        ]);
        executed.ShouldBe(0);
        chatClient.Requests.ShouldBe(0);
        tool.Calls.ShouldBeEmpty();
    }

    // A host that forgot to register a workflow must learn it from the code, and the run must stay
    // resumable for a host that has the registration.
    [Fact]
    public async Task ResumeAsync_GivenAnUnregisteredWorkflow_ShouldThrowWorkflowNotRegistered()
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep: 1);
        var workflow = new CountingWorkflow(_counter, crashPlan);
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => CreateRunner().StartAsync(workflow, StepCount, crashPlan.HostStopping));
        var emptyCatalog = Substitute.For<IWorkflowCatalog>();
        var sut = new WorkflowRunner(_journal, emptyCatalog, _timeProvider, NullLogger<WorkflowRunner>.Instance);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.ResumeAsync(workflow.LastRunId, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.WorkflowNotRegistered);
        _ = emptyCatalog.Received(1).CreateWorkflowScopeAsync(Arg.Is<string>(name => name == CountingWorkflow.WorkflowName), Arg.Any<CancellationToken>());
        (await _journal.GetRunAsync(workflow.LastRunId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
    }

    // Code that changed while a run was unfinished must not be replayed against the old journal.
    [Fact]
    public async Task ResumeAsync_WhenTheCodeRenamedAStep_ShouldThrowJournalMismatchAndKeepTheRunRunning()
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep: 2);
        var workflow = new CountingWorkflow(_counter, crashPlan);
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => CreateRunner().StartAsync(workflow, StepCount, crashPlan.HostStopping));
        _catalog.Add(new DelegateWorkflow<int, int>(CountingWorkflow.WorkflowName, async (context, _, token) =>
            await context.StepAsync("renamed-step", _ => Task.FromResult(1), token)));

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => CreateRunner().ResumeAsync(workflow.LastRunId, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.JournalMismatch);
        (await _journal.GetRunAsync(workflow.LastRunId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
    }

    // Code that dropped steps would finish without replaying part of the journal; that is a
    // mismatch as well.
    [Fact]
    public async Task ResumeAsync_WhenTheCodeDroppedSteps_ShouldThrowJournalMismatch()
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep: 3);
        var workflow = new CountingWorkflow(_counter, crashPlan);
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => CreateRunner().StartAsync(workflow, StepCount, crashPlan.HostStopping));
        _catalog.Add(new DelegateWorkflow<int, int>(CountingWorkflow.WorkflowName, async (context, _, token) =>
            await context.StepAsync("step-0", _ => Task.FromResult(1), token)));

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => CreateRunner().ResumeAsync(workflow.LastRunId, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.JournalMismatch);
    }

    // A host can stop after a step failed and before the run was marked failed; the resume must
    // fail the run with the recorded error instead of running the step again.
    [Fact]
    public async Task ResumeAsync_GivenARecordedFailedStep_ShouldFailTheRunWithTheRecordedError()
    {
        // Arrange
        var runId = Guid.CreateVersion7(s_startTime);
        var recordedError = new RecordedError("Example.PaymentDeclinedException", "The card was declined.");
        await _journal.CreateRunAsync(new WorkflowRun { RunId = runId, WorkflowName = "charging", InputJson = "1", Status = RunStatus.Running, CreatedAt = s_startTime, UpdatedAt = s_startTime }, cancellationToken: TestToken);
        await _journal.AppendStepAsync(new StepRecord { RunId = runId, Sequence = 0, Name = "charge", Status = StepStatus.Failed, Error = recordedError, StartedAt = s_startTime, CompletedAt = s_startTime }, fencingToken: 0, TestToken);
        var calls = 0;
        _catalog.Add(new DelegateWorkflow<int, int>("charging", async (context, _, token) =>
            await context.StepAsync("charge", _ => Task.FromResult(++calls), token)));

        // Act
        var run = await CreateRunner().ResumeAsync(runId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Failed);
        run.Error.ShouldBe(recordedError);
        calls.ShouldBe(0);
    }

    // Once the store works again, the run must finish from the journal: every step was recorded
    // before the store failed, so none of them may run again.
    [Fact]
    public async Task ResumeAsync_AfterTheStoreFailedToRecordTheOutcome_ShouldCompleteWithoutRunningAnyStepAgain()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.FailNextUpdateTo(RunStatus.Completed);
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        await Should.ThrowAsync<AgentLedgerException>(() => CreateRunner(journal).StartAsync(workflow, StepCount, TestToken));

        // Act
        var run = await CreateRunner(journal).ResumeAsync(workflow.LastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe("15");
        Enumerable.Range(0, StepCount).Select(_counter.CountOf).ShouldAllBe(count => count == 1);
    }

    // A step whose record is lost, because the store failed or the process died right after the
    // body, leaves no trace in the journal. It runs again on resume, as the documentation states,
    // and every other step still runs exactly once.
    [Fact]
    public async Task ResumeAsync_GivenAStepWhoseRecordWasLost_ShouldRunOnlyThatStepAgain()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.FailNextAppendOf("step-2");
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        await Should.ThrowAsync<AgentLedgerException>(() => CreateRunner(journal).StartAsync(workflow, StepCount, TestToken));

        // Act
        var run = await CreateRunner(journal).ResumeAsync(workflow.LastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        _counter.CountOf(2).ShouldBe(2);
        new[] { 0, 1, 3, 4 }.Select(_counter.CountOf).ShouldAllBe(count => count == 1);
    }

    // New code may add steps after the recorded ones. They take positions the journal does not hold
    // yet, so they run, while the recorded steps are still replayed.
    [Fact]
    public async Task ResumeAsync_WhenTheCodeAddedAStepAfterTheRecordedOnes_ShouldRunTheNewStep()
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep: 2);
        var workflow = new CountingWorkflow(_counter, crashPlan);
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => CreateRunner().StartAsync(workflow, StepCount, crashPlan.HostStopping));
        _catalog.Add(new DelegateWorkflow<int, int>(CountingWorkflow.WorkflowName, async (context, _, token) =>
        {
            var first = await context.StepAsync("step-0", _ => Task.FromResult(-1), token);
            var second = await context.StepAsync("step-1", _ => Task.FromResult(-1), token);
            var added = await context.StepAsync("added-step", _ => Task.FromResult(10), token);

            return first + second + added;
        }));

        // Act
        var run = await CreateRunner().ResumeAsync(workflow.LastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe("13");
    }

    #endregion

    #region ResumeClaimedAsync

    // What a resumer does: a claimed run is executed to its end and its lease is released, so nobody
    // waits for it to expire.
    [Fact]
    public async Task ResumeClaimedAsync_GivenAClaimedRun_ShouldExecuteItAndReleaseTheLease()
    {
        // Arrange
        var (_, runId, sut) = await EnqueueCountingRunAsync();
        var lease = (await sut.ClaimRunsAsync(maxCount: 10, TestToken)).ShouldHaveSingleItem();

        // Act
        var run = await sut.ResumeClaimedAsync(lease, TestToken);

        // Assert
        lease.RunId.ShouldBe(runId);
        run.ShouldNotBeNull().Status.ShouldBe(RunStatus.Completed);
        Enumerable.Range(0, StepCount).Select(_counter.CountOf).ShouldAllBe(count => count == 1);
        (await _journal.TryClaimRunAsync(runId, RequestOf("another-host"), TestToken)).ShouldNotBeNull();
    }

    // A lease that expired before it was used is worth nothing, even while nobody else claimed the
    // run: another host may do so at any moment, and both would execute the same steps.
    [Fact]
    public async Task ResumeClaimedAsync_GivenAnExpiredLease_ShouldExecuteNothing()
    {
        // Arrange
        var (workflow, runId, sut) = await EnqueueCountingRunAsync();
        var lease = (await sut.ClaimRunsAsync(maxCount: 10, TestToken)).ShouldHaveSingleItem();
        _storeClock.Advance(s_leaseDuration);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.ResumeClaimedAsync(lease, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        workflow.LastRunId.ShouldBe(Guid.Empty);
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
    }

    // A caller can hold a lease for too long. Once another host claimed the run, the old lease must
    // execute nothing, not even an ordinary step, and must not end the lease of the other host.
    [Fact]
    public async Task ResumeClaimedAsync_GivenALeaseThatAnotherHostTookOver_ShouldExecuteNothingAndKeepTheOtherLease()
    {
        // Arrange
        var (workflow, runId, sut) = await EnqueueCountingRunAsync();
        var lease = (await sut.ClaimRunsAsync(maxCount: 10, TestToken)).ShouldHaveSingleItem();
        await TakeOverAsync(runId);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.ResumeClaimedAsync(lease, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        workflow.LastRunId.ShouldBe(Guid.Empty);
        (await _journal.TryClaimRunAsync(runId, RequestOf("a-third-host"), TestToken)).ShouldBeNull();
    }

    // A store that takes longer than the lease to confirm it leaves nothing to work with: by the time
    // of the answer another host may have claimed the run.
    [Fact]
    public async Task ResumeClaimedAsync_WhenTheStoreAnswersAfterTheLease_ShouldExecuteNothing()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        var (workflow, _, sut) = await EnqueueCountingRunAsync(journal);
        var lease = (await sut.ClaimRunsAsync(maxCount: 10, TestToken)).ShouldHaveSingleItem();
        journal.AfterNextRenewal(() => _timeProvider.Advance(s_leaseDuration));

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.ResumeClaimedAsync(lease, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        workflow.LastRunId.ShouldBe(Guid.Empty);
    }

    // A host that stops after a claim, and a store that fails, must both leave the run free, or no
    // other host could take it until the lease expires.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResumeClaimedAsync_WhenTheClaimCannotBeUsed_ShouldGiveItBack(bool hostIsStopping)
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        var (workflow, runId, sut) = await EnqueueCountingRunAsync(journal);
        var lease = (await sut.ClaimRunsAsync(maxCount: 10, TestToken)).ShouldHaveSingleItem();
        if (!hostIsStopping)
        {
            journal.FailNextRenewalWith(new IOException("The connection to the database was lost."));
        }

        // Act
        var resume = () => sut.ResumeClaimedAsync(lease, new CancellationToken(canceled: hostIsStopping));

        // Assert
        if (hostIsStopping)
        {
            await Should.ThrowAsync<OperationCanceledException>(resume);
        }
        else
        {
            await Should.ThrowAsync<IOException>(resume);
        }

        workflow.LastRunId.ShouldBe(Guid.Empty);
        (await _journal.TryClaimRunAsync(runId, RequestOf("another-host"), TestToken)).ShouldNotBeNull();
    }

    // A caller may pass the same lease twice by mistake. The second call must neither execute the run
    // again nor release the lease that the first one works under.
    [Fact]
    public async Task ResumeClaimedAsync_GivenTheSameLeaseTwice_ShouldReturnNullAndKeepTheLease()
    {
        // Arrange
        var (start, release, executions) = AddBlockingWorkflow();
        var sut = CreateRunner();
        var runId = await sut.EnqueueAsync(start.Workflow, 1, TestToken);
        var lease = (await sut.ClaimRunsAsync(maxCount: 10, TestToken)).ShouldHaveSingleItem();
        var first = sut.ResumeClaimedAsync(lease, TestToken);
        await start.Entered.WaitAsync(TimeSpan.FromSeconds(30), TestToken);

        // Act
        var second = await sut.ResumeClaimedAsync(lease, TestToken);
        var otherHost = await _journal.TryClaimRunAsync(runId, RequestOf("another-host"), TestToken);
        release.SetResult(1);
        var run = await first;

        // Assert
        second.ShouldBeNull();
        otherHost.ShouldBeNull();
        run.ShouldNotBeNull().Status.ShouldBe(RunStatus.Completed);
        executions().ShouldBe(1);
    }

    // The lease of a run can expire in the store while this runner still executes it. A resumer of the
    // same runner that then claims the run must not execute it a second time, and must give the new
    // claim back.
    [Fact]
    public async Task ResumeClaimedAsync_WhileThisRunnerExecutesTheRun_ShouldReturnNullAndGiveTheClaimBack()
    {
        // Arrange
        var (start, release, executions) = AddBlockingWorkflow();
        var sut = CreateRunner();
        var running = sut.StartAsync(start.Workflow, 1, TestToken);
        var runId = await start.Entered.WaitAsync(TimeSpan.FromSeconds(30), TestToken);
        _storeClock.Advance(s_leaseDuration);
        var lease = (await sut.ClaimRunsAsync(maxCount: 10, TestToken)).ShouldHaveSingleItem();

        // Act
        var second = await sut.ResumeClaimedAsync(lease, TestToken);
        var otherHost = await _journal.TryClaimRunAsync(runId, RequestOf("another-host"), TestToken);
        release.SetResult(1);

        // Assert
        second.ShouldBeNull();
        otherHost.ShouldNotBeNull();
        executions().ShouldBe(1);
        (await Should.ThrowAsync<AgentLedgerException>(() => running)).ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
    }

    #endregion

    #region ClaimRunsAsync

    // A claim for no run at all is a mistake in the resumer, such as a count of free slots that went
    // below zero, and must not reach the store.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ClaimRunsAsync_GivenLessThanOneRun_ShouldThrowArgumentOutOfRangeException(int maxCount)
    {
        // Act & Assert
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => CreateRunner().ClaimRunsAsync(maxCount, TestToken));
    }

    #endregion

    #region DecideAsync

    // An approval lets the run go on from where it waited: the lookup does not run again, and the
    // refund is paid once.
    [Fact]
    public async Task DecideAsync_GivenAnApproval_ShouldLetTheResumedRunPayTheRefund()
    {
        // Arrange
        var workflow = await StartRefundAsync();
        var sut = CreateRunner();

        // Act
        var decided = await sut.DecideAsync(workflow.LastRunId, RefundApprovalWorkflow.ApprovalName, new ApprovalDecision.Approved { DecidedBy = "alice@example.com" }, TestToken);
        var run = await sut.ResumeAsync(workflow.LastRunId, TestToken);

        // Assert
        decided.Status.ShouldBe(RunStatus.Running);
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize("refunded, approved by alice@example.com"));
        _counter.CountOf(0).ShouldBe(1);
        _counter.CountOf(1).ShouldBe(1);
    }

    // The journal is the record of who approved what: after the decision, the step must still show
    // the request next to the decision.
    [Fact]
    public async Task DecideAsync_GivenAnApproval_ShouldKeepTheRequestNextToTheDecision()
    {
        // Arrange
        var workflow = await StartRefundAsync();
        var sut = CreateRunner();

        // Act
        await sut.DecideAsync(workflow.LastRunId, RefundApprovalWorkflow.ApprovalName, new ApprovalDecision.Approved { DecidedBy = "alice@example.com" }, TestToken);

        // Assert
        var approval = (await _journal.GetStepsAsync(workflow.LastRunId, TestToken)).Last();
        approval.Status.ShouldBe(StepStatus.Completed);
        approval.Request.ShouldBe("Refund 25 EUR for order-1.");
        approval.ResultJson.ShouldNotBeNull().ShouldContain("alice@example.com");
    }

    // A rejection goes to the workflow, which decides what follows; this one does not pay.
    [Fact]
    public async Task DecideAsync_GivenARejection_ShouldHandItToTheWorkflow()
    {
        // Arrange
        var workflow = await StartRefundAsync();
        var sut = CreateRunner();

        // Act
        await sut.DecideAsync(workflow.LastRunId, RefundApprovalWorkflow.ApprovalName, new ApprovalDecision.Rejected { DecidedBy = "bob@example.com", Comment = "Outside the return period." }, TestToken);
        var run = await sut.ResumeAsync(workflow.LastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize("not refunded, rejected by bob@example.com"));
        _counter.CountOf(1).ShouldBe(0);
    }

    // A decision that arrives after the deadline must not revive the run; the run ends as expired.
    [Fact]
    public async Task DecideAsync_AfterTheDeadline_ShouldThrowApprovalExpiredAndEndTheRun()
    {
        // Arrange
        var workflow = await StartRefundAsync();
        _timeProvider.Advance(RefundApprovalWorkflow.ExpiresAfter);
        var sut = CreateRunner();

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() =>
            sut.DecideAsync(workflow.LastRunId, RefundApprovalWorkflow.ApprovalName, new ApprovalDecision.Approved { DecidedBy = "alice@example.com" }, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.ApprovalExpired);
        (await sut.GetRunAsync(workflow.LastRunId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Expired);
    }

    // A second decision must not overwrite the first one; the run no longer waits after the first.
    [Fact]
    public async Task DecideAsync_GivenARunThatNoLongerWaits_ShouldThrowRunNotWaiting()
    {
        // Arrange
        var workflow = await StartRefundAsync();
        var sut = CreateRunner();
        await sut.DecideAsync(workflow.LastRunId, RefundApprovalWorkflow.ApprovalName, new ApprovalDecision.Approved { DecidedBy = "alice@example.com" }, TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() =>
            sut.DecideAsync(workflow.LastRunId, RefundApprovalWorkflow.ApprovalName, new ApprovalDecision.Rejected { DecidedBy = "bob@example.com" }, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.RunNotWaiting);
    }

    // A decision for another step must not be taken for the approval that waits.
    [Fact]
    public async Task DecideAsync_GivenAnotherStepName_ShouldThrowApprovalNotWaiting()
    {
        // Arrange
        var workflow = await StartRefundAsync();
        var sut = CreateRunner();

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() =>
            sut.DecideAsync(workflow.LastRunId, "approve-discount", new ApprovalDecision.Approved { DecidedBy = "alice@example.com" }, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.ApprovalNotWaiting);
    }

    // A store that fails at either write of a decision must not lose the approval: the run waits
    // again, at once or after the next resume, and the decision can be sent again.
    [Theory]
    [InlineData(FailingWrite.Run)]
    [InlineData(FailingWrite.Step)]
    public async Task DecideAsync_WhenTheStoreFailsToRecordTheDecision_ShouldLetTheDecisionBeSentAgain(FailingWrite failingWrite)
    {
        // Arrange
        var workflow = await StartRefundAsync();
        var faultyJournal = new FaultyJournalStore(_journal);
        FailNextWrite(faultyJournal, failingWrite, RefundApprovalWorkflow.ApprovalName);
        var sut = CreateRunner(faultyJournal);
        var approval = new ApprovalDecision.Approved { DecidedBy = "alice@example.com" };
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.DecideAsync(workflow.LastRunId, RefundApprovalWorkflow.ApprovalName, approval, TestToken));

        // Act
        var waitingAgain = await sut.ResumeAsync(workflow.LastRunId, TestToken);
        await sut.DecideAsync(workflow.LastRunId, RefundApprovalWorkflow.ApprovalName, approval, TestToken);
        var run = await sut.ResumeAsync(workflow.LastRunId, TestToken);

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.JournalWriteFailed);
        waitingAgain.Status.ShouldBe(RunStatus.Waiting);
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize("refunded, approved by alice@example.com"));
        _counter.CountOf(0).ShouldBe(1);
        _counter.CountOf(1).ShouldBe(1);
    }

    #endregion

    #region SettleOutcomeAsync

    // A person who sees the charge at the payment provider settles that the call took effect; the
    // run must go on with that output, and the card must not be charged again.
    [Fact]
    public async Task SettleOutcomeAsync_GivenACallThatTookEffect_ShouldLetTheResumedRunGoOnWithItsOutput()
    {
        // Arrange
        var (tool, runId) = await StartPaymentWithUnknownOutcomeAsync();
        var charge = tool.Charges.ShouldHaveSingleItem();
        var sut = CreateRunner();

        // Act
        var settled = await sut.SettleOutcomeAsync(runId, FakePaymentTool.ToolName, new OutcomeSettlement<PaymentReceipt>.TookEffect { SettledBy = "alice@example.com", Output = charge }, TestToken);
        var run = await sut.ResumeAsync(runId, TestToken);

        // Assert
        settled.Status.ShouldBe(RunStatus.Running);
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize(charge));
        tool.Calls.ShouldHaveSingleItem();
    }

    // A person who finds no charge settles that the call did not take effect; the workflow gets a
    // failed step and decides, and nothing calls the tool behind its back.
    [Fact]
    public async Task SettleOutcomeAsync_GivenACallThatDidNotTakeEffect_ShouldFailTheStepOnResume()
    {
        // Arrange
        var (tool, runId) = await StartPaymentWithUnknownOutcomeAsync();
        var sut = CreateRunner();

        // Act
        await sut.SettleOutcomeAsync(runId, FakePaymentTool.ToolName, new OutcomeSettlement<PaymentReceipt>.DidNotTakeEffect { SettledBy = "alice@example.com", Reason = "No charge at the provider." }, TestToken);
        var run = await sut.ResumeAsync(runId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Failed);
        run.Error.ShouldNotBeNull().Message.ShouldContain("No charge at the provider.");
        tool.Calls.ShouldHaveSingleItem();
    }

    // Only an unknown outcome can be settled; a settlement must never overwrite a known one.
    [Fact]
    public async Task SettleOutcomeAsync_GivenARunWithoutAnUnknownOutcome_ShouldThrowOutcomeNotUnknown()
    {
        // Arrange
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);
        var sut = CreateRunner();
        var runId = await sut.StartAsync(workflow, StepCount, TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() =>
            sut.SettleOutcomeAsync(runId, "step-0", new OutcomeSettlement<int>.TookEffect { SettledBy = "alice@example.com", Output = 1 }, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.OutcomeNotUnknown);
    }

    // A settlement for another step must not be taken for the one whose outcome is unknown.
    [Fact]
    public async Task SettleOutcomeAsync_GivenAnotherStepName_ShouldThrowOutcomeNotUnknown()
    {
        // Arrange
        var (_, runId) = await StartPaymentWithUnknownOutcomeAsync();
        var sut = CreateRunner();

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() =>
            sut.SettleOutcomeAsync(runId, "refund-card", new OutcomeSettlement<PaymentReceipt>.DidNotTakeEffect { SettledBy = "alice@example.com", Reason = "Wrong step." }, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.OutcomeNotUnknown);
    }

    // An output of another type than the tool returns would read back as default values or fail on
    // every resume, and could not be settled again; it must be refused while the outcome is still
    // unknown, so the person can settle it with the right type.
    [Fact]
    public async Task SettleOutcomeAsync_GivenAnOutputOfAnotherType_ShouldThrowSettlementOutputMismatchAndKeepTheOutcomeUnknown()
    {
        // Arrange
        var (tool, runId) = await StartPaymentWithUnknownOutcomeAsync();
        var charge = tool.Charges.ShouldHaveSingleItem();
        var sut = CreateRunner();
        var wrongSettlement = new OutcomeSettlement<PaymentRequest>.TookEffect { SettledBy = "alice@example.com", Output = new PaymentRequest(charge.OrderId, charge.Amount) };

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.SettleOutcomeAsync(runId, FakePaymentTool.ToolName, wrongSettlement, TestToken));
        await sut.SettleOutcomeAsync(runId, FakePaymentTool.ToolName, new OutcomeSettlement<PaymentReceipt>.TookEffect { SettledBy = "alice@example.com", Output = charge }, TestToken);
        var run = await sut.ResumeAsync(runId, TestToken);

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.SettlementOutputMismatch);
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize(charge));
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldHaveSingleItem().OutputType.ShouldBe(typeof(PaymentReceipt).FullName);
    }

    // A run can wait for its settlement across a deployment, so the recorded output type must not
    // name assembly versions, which the arguments of a generic type would carry; the same type must
    // still be accepted.
    [Fact]
    public async Task SettleOutcomeAsync_GivenAGenericOutputType_ShouldRecordItWithoutVersionsAndAcceptIt()
    {
        // Arrange
        var receipts = new List<PaymentReceipt> { new("payment-1", "order-1", 25.00m, "key-1") };
        var tool = new DelegateTool<PaymentRequest, List<PaymentReceipt>>("charge-cards", ToolPolicy.NeverRetried, (_, _, _) => throw new TimeoutException("The payment API did not answer in time."));
        var workflow = new DelegateWorkflow<PaymentRequest, List<PaymentReceipt>>("paying-many", (context, input, token) => context.CallToolAsync(tool, input, token));
        _catalog.Add(workflow);
        var sut = CreateRunner();
        var runId = await sut.StartAsync(workflow, new PaymentRequest("order-1", 25.00m), TestToken);

        // Act
        await sut.SettleOutcomeAsync(runId, "charge-cards", new OutcomeSettlement<List<PaymentReceipt>>.TookEffect { SettledBy = "alice@example.com", Output = receipts }, TestToken);
        var run = await sut.ResumeAsync(runId, TestToken);

        // Assert
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldHaveSingleItem().OutputType.ShouldBe($"System.Collections.Generic.List`1[{typeof(PaymentReceipt).FullName}]");
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize(receipts));
    }

    // An output that cannot be read back would stop every resume, and a settled step takes no second
    // settlement; it must be refused while the outcome is still unknown.
    [Fact]
    public async Task SettleOutcomeAsync_GivenAnOutputThatCannotBeReadBack_ShouldRefuseItAndKeepTheOutcomeUnknown()
    {
        // Arrange
        var tool = new DelegateTool<PaymentRequest, IReceipt>("charge-card", ToolPolicy.NeverRetried, (_, _, _) => throw new TimeoutException("The payment API did not answer in time."));
        var workflow = new DelegateWorkflow<PaymentRequest, string>("paying-by-interface", async (context, input, token) => (await context.CallToolAsync(tool, input, token)).PaymentId);
        _catalog.Add(workflow);
        var sut = CreateRunner();
        var runId = await sut.StartAsync(workflow, new PaymentRequest("order-1", 25.00m), TestToken);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() =>
            sut.SettleOutcomeAsync(runId, "charge-card", new OutcomeSettlement<IReceipt>.TookEffect { SettledBy = "alice@example.com", Output = new Receipt("payment-1") }, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.OutcomeUnknown);
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldHaveSingleItem().Status.ShouldBe(StepStatus.OutcomeUnknown);
    }

    // A settled output that reads back empty would go on as a payment without an id, and the step could
    // not be settled again.
    [Fact]
    public async Task SettleOutcomeAsync_GivenAnOutputThatLosesValuesInJson_ShouldRefuseItAndKeepTheOutcomeUnknown()
    {
        // Arrange
        var tool = new DelegateTool<PaymentRequest, ReceiptWithAPrivateSetter>("charge-card", ToolPolicy.NeverRetried, (_, _, _) => throw new TimeoutException("The payment API did not answer in time."));
        var workflow = new DelegateWorkflow<PaymentRequest, string?>("paying-with-loss", async (context, input, token) => (await context.CallToolAsync(tool, input, token)).PaymentId);
        _catalog.Add(workflow);
        var sut = CreateRunner();
        var runId = await sut.StartAsync(workflow, new PaymentRequest("order-1", 25.00m), TestToken);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() =>
            sut.SettleOutcomeAsync(runId, "charge-card", new OutcomeSettlement<ReceiptWithAPrivateSetter>.TookEffect { SettledBy = "alice@example.com", Output = ReceiptWithAPrivateSetter.Create("payment-1") }, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        exception.Message.ShouldContain("$.PaymentId");
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.OutcomeUnknown);
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldHaveSingleItem().Status.ShouldBe(StepStatus.OutcomeUnknown);
    }

    // A store that fails at either write of a settlement must not strand the run: its outcome is
    // unknown again, at once or after the next resume, and the settlement can be sent again.
    [Theory]
    [InlineData(FailingWrite.Run)]
    [InlineData(FailingWrite.Step)]
    public async Task SettleOutcomeAsync_WhenTheStoreFailsToRecordTheSettlement_ShouldLetTheSettlementBeSentAgain(FailingWrite failingWrite)
    {
        // Arrange
        var (tool, runId) = await StartPaymentWithUnknownOutcomeAsync();
        var charge = tool.Charges.ShouldHaveSingleItem();
        var faultyJournal = new FaultyJournalStore(_journal);
        FailNextWrite(faultyJournal, failingWrite, FakePaymentTool.ToolName);
        var sut = CreateRunner(faultyJournal);
        var settlement = new OutcomeSettlement<PaymentReceipt>.TookEffect { SettledBy = "alice@example.com", Output = charge };
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.SettleOutcomeAsync(runId, FakePaymentTool.ToolName, settlement, TestToken));

        // Act
        var unknownAgain = await sut.ResumeAsync(runId, TestToken);
        await sut.SettleOutcomeAsync(runId, FakePaymentTool.ToolName, settlement, TestToken);
        var run = await sut.ResumeAsync(runId, TestToken);

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.JournalWriteFailed);
        unknownAgain.Status.ShouldBe(RunStatus.OutcomeUnknown);
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize(charge));
        tool.Calls.ShouldHaveSingleItem();
    }

    #endregion

    #region GetRunAsync

    // An unknown id must read as "no run", so a caller can tell it apart from a run that failed.
    [Fact]
    public async Task GetRunAsync_GivenAnUnknownRun_ShouldReturnNull()
    {
        // Arrange
        var sut = CreateRunner();

        // Act
        var run = await sut.GetRunAsync(Guid.CreateVersion7(s_startTime), TestToken);

        // Assert
        run.ShouldBeNull();
    }

    #endregion

    // JSON writes a value of this type, but cannot create one when it reads it back.
    private interface IReceipt
    {
        string PaymentId { get; }
    }

    private sealed record Receipt(string PaymentId) : IReceipt;

    private sealed class ReceiptWithAField
    {
        public string? PaymentId;
    }

    private sealed class ReceiptWithAPrivateSetter
    {
        public string? PaymentId { get; private set; }

        public static ReceiptWithAPrivateSetter Create(string paymentId)
        {
            return new ReceiptWithAPrivateSetter { PaymentId = paymentId };
        }
    }

    private sealed class ReceiptWithoutASetterForItsLines
    {
        public List<string> Lines { get; } = [];
    }

    private sealed record TimedOrder(string OrderId, DateTimeOffset OrderedAt)
    {
        public TimeSpan Age => TimeProvider.System.GetUtcNow() - OrderedAt;
    }

    /// <summary>
    /// Which of the two writes of a decision or a settlement the store fails.
    /// </summary>
    public enum FailingWrite
    {
        Run,
        Step
    }

    private static void FailNextWrite(FaultyJournalStore journal, FailingWrite failingWrite, string stepName)
    {
        if (failingWrite is FailingWrite.Run)
        {
            journal.FailNextUpdateTo(RunStatus.Running);
        }
        else
        {
            journal.FailNextCompletionOf(stepName);
        }
    }

    private static LeaseRequest RequestOf(string owner)
    {
        return new LeaseRequest { Owner = owner, Duration = s_leaseDuration };
    }

    // Another host takes the run over: by the clock of the store the lease of this runner expired,
    // while the clock of this runner did not move.
    private async Task TakeOverAsync(Guid runId)
    {
        _storeClock.Advance(TimeSpan.FromMinutes(5));
        (await _journal.TryClaimRunAsync(runId, RequestOf("another-host"), TestToken)).ShouldNotBeNull();
    }

    // Moves the clock a second at a time until the task ends, with a pause in real time after each
    // step, so the runner sets its next timer before the clock goes on. It gives up after ten
    // minutes on the fake clock, so a regression fails the test instead of hanging it.
    private async Task AdvanceUntilAsync(Task task)
    {
        for (var second = 0; second < 600 && !task.IsCompleted; second++)
        {
            _timeProvider.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(task, Task.Delay(TimeSpan.FromMilliseconds(15), TestToken));
        }

        task.IsCompleted.ShouldBeTrue("The run did not stop.");
    }

    private CountingWorkflow AddCountingWorkflow()
    {
        var workflow = new CountingWorkflow(_counter, CrashPlan.Never);
        _catalog.Add(workflow);

        return workflow;
    }

    // A workflow whose input has properties, for the comparison of two inputs; it is only enqueued.
    private DelegateWorkflow<PaymentRequest, string> AddPaymentWorkflow()
    {
        var workflow = new DelegateWorkflow<PaymentRequest, string>("paying", (_, input, _) => Task.FromResult(input.OrderId));
        _catalog.Add(workflow);

        return workflow;
    }

    // A run of the counting workflow as the first request left it in the store.
    private static WorkflowRun CreateStoredRun(string inputJson)
    {
        return new WorkflowRun
        {
            RunId = s_chosenRunId,
            WorkflowName = CountingWorkflow.WorkflowName,
            InputJson = inputJson,
            Status = RunStatus.Running,
            CreatedAt = s_startTime,
            UpdatedAt = s_startTime
        };
    }

    // The run of the counting workflow on another host, which holds its lease and recorded one step.
    private async Task StoreRunOfAnotherHostAsync()
    {
        await _journal.CreateRunAsync(CreateStoredRun(StepCount.ToString(CultureInfo.InvariantCulture)), RequestOf("another-host"), TestToken);
        var firstStep = new StepRecord { RunId = s_chosenRunId, Sequence = 0, Name = "step-0", Status = StepStatus.Completed, ResultJson = "1", StartedAt = s_startTime, CompletedAt = s_startTime };
        await _journal.AppendStepAsync(firstStep, fencingToken: 1, TestToken);
    }

    private async Task<(CountingWorkflow Workflow, Guid RunId, WorkflowRunner Runner)> EnqueueCountingRunAsync(IJournalStore? journal = null)
    {
        var workflow = AddCountingWorkflow();
        var runner = CreateRunner(journal);

        return (workflow, await runner.EnqueueAsync(workflow, StepCount, TestToken), runner);
    }

    // A workflow with one step that waits until the test releases it, the way a run waits for a slow
    // model, with the id of its run once the step began and the number of times the step ran.
    private ((DelegateWorkflow<int, int> Workflow, Task<Guid> Entered) Start, TaskCompletionSource<int> Release, Func<int> Executions) AddBlockingWorkflow()
    {
        var entered = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var executions = 0;
        var workflow = new DelegateWorkflow<int, int>("blocking", (context, _, token) => context.StepAsync("wait-for-the-model", _ =>
        {
            Interlocked.Increment(ref executions);
            entered.TrySetResult(context.RunId);
            return release.Task;
        }, token));
        _catalog.Add(workflow);

        return ((workflow, entered.Task), release, () => Volatile.Read(ref executions));
    }

    // Tries every way to start a run with the input: each must refuse it before the store is asked.
    private async Task ShouldStoreNothingAsync<TInput>(TInput input)
    {
        var executions = 0;
        var workflow = new DelegateWorkflow<TInput, int>("with-loss", (_, _, _) => Task.FromResult(++executions));
        _catalog.Add(workflow);
        var journal = Substitute.For<IJournalStore>();
        var sut = CreateRunner(journal);
        Func<Task>[] starts =
        [
            () => sut.StartAsync(workflow, input, TestToken),
            () => sut.StartAsync(workflow, input, s_chosenRunId, TestToken),
            () => sut.EnqueueAsync(workflow, input, TestToken),
            () => sut.EnqueueAsync(workflow, input, s_chosenRunId, TestToken)
        ];

        foreach (var start in starts)
        {
            (await Should.ThrowAsync<AgentLedgerException>(start)).ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        }

        executions.ShouldBe(0);
        journal.ReceivedCalls().ShouldBeEmpty();
    }

    private WorkflowRunner CreateRunner(IJournalStore? journal = null)
    {
        return new WorkflowRunner(journal ?? _journal, _catalog, _timeProvider, NullLogger<WorkflowRunner>.Instance, s_runnerOptions);
    }

    // Starts a payment that charges the card but loses its answer, with a tool that is never
    // retried, so the run stops with an unknown outcome.
    private async Task<(FakePaymentTool Tool, Guid RunId)> StartPaymentWithUnknownOutcomeAsync()
    {
        var tool = new FakePaymentTool(ToolPolicy.NeverRetried) { Failure = PaymentFailure.TimeOutAfterCharging };
        var workflow = new DelegateWorkflow<PaymentRequest, PaymentReceipt>("paying", (context, input, token) => context.CallToolAsync(tool, input, token));
        _catalog.Add(workflow);
        var runId = await CreateRunner().StartAsync(workflow, new PaymentRequest("order-1", 25.00m), TestToken);

        return (tool, runId);
    }

    // Starts a refund of 25 EUR that stops at its approval, the way a real run waits for a person.
    private async Task<RefundApprovalWorkflow> StartRefundAsync()
    {
        var workflow = new RefundApprovalWorkflow(_counter);
        _catalog.Add(workflow);
        await CreateRunner().StartAsync(workflow, 25m, TestToken);

        return workflow;
    }
}
