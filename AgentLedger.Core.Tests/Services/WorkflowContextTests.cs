using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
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
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Polly.Timeout;

namespace AgentLedger.Core.Tests.Services;

// The context is internal, so these tests drive it through the runner, the way a workflow sees it.
public class WorkflowContextTests
{
    private static readonly DateTimeOffset s_startTime = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
    private static readonly PaymentRequest s_payment = new("order-1", 25.00m);

    // Three attempts without a wait between them, so a test that spends a budget needs no clock.
    private static readonly RetryBudget s_quickBudget = new(MaxAttempts: 3, AttemptTimeout: TimeSpan.FromSeconds(10), BaseDelay: TimeSpan.Zero);

    private readonly InMemoryJournalStore _journal;
    private readonly FakeTimeProvider _timeProvider = new(s_startTime);
    private readonly DictionaryWorkflowCatalog _catalog = new();
    private readonly WorkflowRunner _sut;
    private Guid _lastRunId;

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public WorkflowContextTests()
    {
        _journal = new InMemoryJournalStore(_timeProvider);
        _sut = new WorkflowRunner(_journal, _catalog, _timeProvider, NullLogger<WorkflowRunner>.Instance);
    }

    #region StepAsync

    // A step without a result, such as sending a mail, must be recorded like any other step and
    // skipped on resume, or the mail goes out twice.
    [Fact]
    public async Task StepAsync_GivenAStepWithoutAResult_ShouldRecordItAndSkipItOnResume()
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep: 0);
        var runId = Guid.Empty;
        var mailsSent = 0;
        var workflow = new DelegateWorkflow<int, int>("mailing", async (context, input, token) =>
        {
            runId = context.RunId;
            await context.StepAsync("send-mail", _ =>
            {
                mailsSent++;
                return Task.CompletedTask;
            }, token);
            await context.StepAsync("after-the-mail", stepToken =>
            {
                crashPlan.CrashIfDue(0, stepToken);
                return Task.FromResult(true);
            }, token);

            return input;
        });
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, 1, crashPlan.HostStopping));

        // Act
        var run = await _sut.ResumeAsync(runId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        mailsSent.ShouldBe(1);
    }

    // A loose object reads back as a JsonElement on a replay. The first attempt must return the
    // same, or the workflow could take another branch after a resume.
    [Fact]
    public async Task StepAsync_GivenAnObjectResult_ShouldReturnWhatAReplayReturns()
    {
        // Arrange
        var workflow = new DelegateWorkflow<int, string>("loose", async (context, _, token) =>
        {
            var value = await context.StepAsync<object>("read-count", _ => Task.FromResult<object>(42), token);
            return value.GetType().Name;
        });
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, 1, TestToken);

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().OutputJson.ShouldBe(JsonSerializer.Serialize(nameof(JsonElement)));
    }

    // Loops call the same step name again; every call needs its own place in the journal.
    [Fact]
    public async Task StepAsync_GivenARepeatedName_ShouldNumberTheOccurrences()
    {
        // Arrange
        var workflow = new DelegateWorkflow<int, int>("looping", async (context, input, token) =>
        {
            for (var index = 0; index < input; index++)
            {
                await context.StepAsync("send-reminder", _ => Task.FromResult(index), token);
            }

            return input;
        });
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, 3, TestToken);

        // Assert
        (await _journal.GetStepsAsync(runId, TestToken)).Select(step => step.Name).ShouldBe(["send-reminder", "send-reminder#2", "send-reminder#3"]);
    }

    // A name with '#' could collide with a numbered repeat, and the 'agentledger:' prefix belongs to
    // the steps the library records itself.
    [Theory]
    [InlineData("send-reminder#2")]
    [InlineData("agentledger:utc-now")]
    public async Task StepAsync_GivenAReservedName_ShouldFailTheRunWithArgumentException(string name)
    {
        // Arrange
        var workflow = new DelegateWorkflow<int, int>("reserved", async (context, _, token) =>
            await context.StepAsync(name, _ => Task.FromResult(1), token));
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, 1, TestToken);

        // Assert
        var run = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Failed);
        run.Error.ShouldNotBeNull().Type.ShouldBe(typeof(ArgumentException).FullName);
    }

    // Two steps that overlap would get their positions in a different order on every attempt, so
    // the second one must be refused.
    [Fact]
    public async Task StepAsync_WhenAnotherStepIsStillRunning_ShouldFailTheRunWithInvalidOperationException()
    {
        // Arrange
        var release = new TaskCompletionSource<int>();
        var workflow = new DelegateWorkflow<int, int>("overlapping", async (context, _, token) =>
        {
            var first = context.StepAsync("first", _ => release.Task, token);
            var second = context.StepAsync("second", _ => Task.FromResult(2), token);
            release.SetResult(1);

            return await first + await second;
        });
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, 1, TestToken);

        // Assert
        var run = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Failed);
        run.Error.ShouldNotBeNull().Type.ShouldBe(typeof(InvalidOperationException).FullName);
    }

    // A workflow that passes no token to a step must still be stoppable, so the action gets a token
    // that stops with the run.
    [Fact]
    public async Task StepAsync_GivenNoTokenOfItsOwn_ShouldGiveTheActionATokenThatStopsWithTheRun()
    {
        // Arrange
        using var host = new CancellationTokenSource();
        var stoppedWithTheRun = false;
        var workflow = new DelegateWorkflow<int, int>("forgetful", async (context, _, _) =>
            await context.StepAsync("wait", stepToken =>
            {
                host.Cancel();
                stoppedWithTheRun = stepToken.IsCancellationRequested;
                return Task.FromResult(1);
            }, CancellationToken.None));
        _catalog.Add(workflow);

        // Act
        // The host stopped, so the run stays running although its last step finished.
        await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, 1, host.Token));

        // Assert
        stoppedWithTheRun.ShouldBeTrue();
    }

    // A workflow may catch a failed step and go on. On replay the original exception no longer
    // exists, so both attempts must throw the same type, or the resumed run takes another branch.
    [Fact]
    public async Task StepAsync_GivenAFailedStepThatTheWorkflowCatches_ShouldTakeTheSameBranchAfterAResume()
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep: 0);
        var runId = Guid.Empty;
        var charges = 0;
        var workflow = new DelegateWorkflow<int, string>("catching", async (context, _, token) =>
        {
            runId = context.RunId;
            string outcome;
            try
            {
                await context.StepAsync<int>("charge", _ =>
                {
                    charges++;
                    throw new InvalidOperationException("The card was declined.");
                }, token);
                outcome = "charged";
            }
            catch (StepFailedException exception)
            {
                outcome = $"declined: {exception.Error.Message}";
            }

            await context.StepAsync("notify", stepToken =>
            {
                crashPlan.CrashIfDue(0, stepToken);
                return Task.FromResult(true);
            }, token);

            return outcome;
        });
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, 1, crashPlan.HostStopping));

        // Act
        var run = await _sut.ResumeAsync(runId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize("declined: The card was declined."));
        charges.ShouldBe(1);
    }

    // A result type that changed while a run was unfinished cannot be read back; the caller must
    // learn which step and why.
    [Fact]
    public async Task StepAsync_GivenARecordedResultOfAnotherType_ShouldThrowStepResultUnreadable()
    {
        // Arrange
        var runId = Guid.CreateVersion7(s_startTime);
        await _journal.CreateRunAsync(new WorkflowRun { RunId = runId, WorkflowName = "typed", InputJson = "1", Status = RunStatus.Running, CreatedAt = s_startTime, UpdatedAt = s_startTime }, cancellationToken: TestToken);
        await _journal.AppendStepAsync(new StepRecord { RunId = runId, Sequence = 0, Name = "look-up-order", Status = StepStatus.Completed, ResultJson = "\"ORDER-1\"", StartedAt = s_startTime, CompletedAt = s_startTime }, fencingToken: 0, TestToken);
        _catalog.Add(new DelegateWorkflow<int, int>("typed", async (context, _, token) =>
            await context.StepAsync("look-up-order", _ => Task.FromResult(42), token)));

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.ResumeAsync(runId, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
    }

    // A member renamed while a run was unfinished used to resume as 0, and the run completed with it.
    // The run must wait for code that keeps the recorded name instead.
    [Fact]
    public async Task StepAsync_GivenARenamedMemberOfARecordedResult_ShouldStopTheResumeUntilTheNameIsKept()
    {
        // Arrange
        var runId = Guid.CreateVersion7(s_startTime);
        await _journal.CreateRunAsync(new WorkflowRun { RunId = runId, WorkflowName = "pricing", InputJson = "1", Status = RunStatus.Running, CreatedAt = s_startTime, UpdatedAt = s_startTime }, cancellationToken: TestToken);
        await _journal.AppendStepAsync(new StepRecord { RunId = runId, Sequence = 0, Name = "look-up-price", Status = StepStatus.Completed, ResultJson = """{"Amount":25}""", StartedAt = s_startTime, CompletedAt = s_startTime }, fencingToken: 0, TestToken);
        _catalog.Add(new DelegateWorkflow<int, decimal>("pricing", async (context, _, token) =>
            (await context.StepAsync("look-up-price", _ => Task.FromResult(new RenamedPrice { Total = 1 }), token)).Total));

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.ResumeAsync(runId, TestToken));
        var status = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status;
        _catalog.Add(new DelegateWorkflow<int, decimal>("pricing", async (context, _, token) =>
            (await context.StepAsync("look-up-price", _ => Task.FromResult(new RenamedPriceThatKeepsTheName { Total = 1 }), token)).Total));
        var run = await _sut.ResumeAsync(runId, TestToken);

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        status.ShouldBe(RunStatus.Running);
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe("25");
    }

    // The work of the step is done, only its type cannot be read back from JSON. Failing the run
    // would lose the work for good, so the result stays in the journal and the run goes on once the
    // type is fixed, without running the step again.
    [Fact]
    public async Task StepAsync_GivenAResultThatCannotBeReadBack_ShouldKeepItAndGoOnOnceTheTypeIsFixed()
    {
        // Arrange
        var lookups = 0;
        var workflow = new DelegateWorkflow<string, string>("looking-up", async (context, input, token) =>
        {
            _lastRunId = context.RunId;
            return (await context.StepAsync<IOrder>("look-up-order", _ =>
            {
                lookups++;
                return Task.FromResult<IOrder>(new Order(input));
            }, token)).OrderId;
        });
        _catalog.Add(workflow);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.StartAsync(workflow, "order-1", TestToken));
        var status = (await _journal.GetRunAsync(_lastRunId, TestToken)).ShouldNotBeNull().Status;
        var step = (await _journal.GetStepsAsync(_lastRunId, TestToken)).ShouldHaveSingleItem();
        _catalog.Add(new DelegateWorkflow<string, string>("looking-up", async (context, input, token) =>
            (await context.StepAsync("look-up-order", _ =>
            {
                lookups++;
                return Task.FromResult(new Order(input));
            }, token)).OrderId));
        var run = await _sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        status.ShouldBe(RunStatus.Running);
        step.Status.ShouldBe(StepStatus.Completed);
        step.ResultJson.ShouldBe("""{"OrderId":"order-1"}""");
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize("order-1"));
        lookups.ShouldBe(1);
    }

    // The parts of a tuple never reach the journal, so after the step they would be gone for good and the
    // workflow would go on with defaults. The type says so before the step runs, when nothing is lost yet.
    [Fact]
    public async Task StepAsync_GivenAResultWithFieldsThatJsonLeavesOut_ShouldNotRunTheStepUntilTheTypeIsFixed()
    {
        // Arrange
        var lookups = 0;
        var workflow = new DelegateWorkflow<string, string>("looking-up", async (context, input, token) =>
        {
            _lastRunId = context.RunId;
            return (await context.StepAsync("look-up-order", _ =>
            {
                lookups++;
                return Task.FromResult((OrderId: input, Amount: 25.00m));
            }, token)).OrderId;
        });
        _catalog.Add(workflow);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.StartAsync(workflow, "order-1", TestToken));
        var lookupsWithTheTuple = lookups;
        var stored = (await _journal.GetRunAsync(_lastRunId, TestToken)).ShouldNotBeNull();
        var steps = await _journal.GetStepsAsync(_lastRunId, TestToken);
        _catalog.Add(new DelegateWorkflow<string, string>("looking-up", async (context, input, token) =>
            (await context.StepAsync("look-up-order", _ =>
            {
                lookups++;
                return Task.FromResult(new Order(input));
            }, token)).OrderId));
        var run = await _sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        exception.Message.ShouldContain("Item1");
        lookupsWithTheTuple.ShouldBe(0);
        stored.Status.ShouldBe(RunStatus.Running);
        steps.ShouldBeEmpty();
        run.OutputJson.ShouldBe(JsonSerializer.Serialize("order-1"));
        lookups.ShouldBe(1);
    }

    // A step that 0.1.0 recorded gave its workflow the same empty tuple on the first attempt, and its
    // work is done, so the upgrade must not stop the run at it.
    [Fact]
    public async Task StepAsync_GivenARecordedResultWithFieldsThatJsonLeftOut_ShouldReplayIt()
    {
        // Arrange
        var runId = Guid.CreateVersion7(s_startTime);
        await _journal.CreateRunAsync(new WorkflowRun { RunId = runId, WorkflowName = "counting", InputJson = "1", Status = RunStatus.Running, CreatedAt = s_startTime, UpdatedAt = s_startTime }, cancellationToken: TestToken);
        await _journal.AppendStepAsync(new StepRecord { RunId = runId, Sequence = 0, Name = "count", Status = StepStatus.Completed, ResultJson = "{}", StartedAt = s_startTime, CompletedAt = s_startTime }, fencingToken: 0, TestToken);
        _catalog.Add(new DelegateWorkflow<int, int>("counting", async (context, _, token) =>
            (await context.StepAsync("count", _ => Task.FromResult((Orders: 42, Lines: 7)), token)).Orders));

        // Act
        var run = await _sut.ResumeAsync(runId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe("0");
    }

    // A workflow that catches everything around a step must not complete its run with a value it made
    // up for the one it could not read.
    [Fact]
    public async Task StepAsync_WhenTheWorkflowCatchesAnUnreadableResult_ShouldKeepTheRunRunning()
    {
        // Arrange
        var workflow = new DelegateWorkflow<string, string>("guessing", async (context, input, token) =>
        {
            _lastRunId = context.RunId;
            try
            {
                return (await context.StepAsync<IOrder>("look-up-order", _ => Task.FromResult<IOrder>(new Order(input)), token)).OrderId;
            }
            catch (Exception)
            {
                return "unknown";
            }
        });
        _catalog.Add(workflow);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.StartAsync(workflow, "order-1", TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        (await _journal.GetRunAsync(_lastRunId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
    }

    // A completed step always has a value, also when it is the text null. One without a value comes
    // from a store that lost it, and must not read as 0 or as an empty order.
    [Fact]
    public async Task StepAsync_GivenACompletedStepWithoutAValue_ShouldThrowStepResultUnreadable()
    {
        // Arrange
        var runId = Guid.CreateVersion7(s_startTime);
        await _journal.CreateRunAsync(new WorkflowRun { RunId = runId, WorkflowName = "typed", InputJson = "1", Status = RunStatus.Running, CreatedAt = s_startTime, UpdatedAt = s_startTime }, cancellationToken: TestToken);
        await _journal.AppendStepAsync(new StepRecord { RunId = runId, Sequence = 0, Name = "count-orders", Status = StepStatus.Completed, StartedAt = s_startTime, CompletedAt = s_startTime }, fencingToken: 0, TestToken);
        _catalog.Add(new DelegateWorkflow<int, int>("typed", async (context, _, token) =>
            await context.StepAsync("count-orders", _ => Task.FromResult(42), token)));

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.ResumeAsync(runId, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
    }

    // A workflow that caught a store failure must not go on with its next step: the step before it
    // is missing from the journal, so a resume would read the next one in its place.
    [Fact]
    public async Task StepAsync_AfterTheWorkflowCaughtAStoreFailure_ShouldNotRunTheNextStep()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.FailNextAppendOf("reserve-stock");
        var sut = new WorkflowRunner(journal, _catalog, _timeProvider, NullLogger<WorkflowRunner>.Instance);
        var runId = Guid.Empty;
        var mailsSent = 0;
        var workflow = new DelegateWorkflow<int, int>("catching", async (context, _, token) =>
        {
            runId = context.RunId;
            try
            {
                await context.StepAsync("reserve-stock", _ => Task.CompletedTask, token);
            }
            catch (AgentLedgerException)
            {
                // The workflow takes it for a failed step and goes on.
            }

            return await context.StepAsync("send-mail", _ => Task.FromResult(++mailsSent), token);
        });
        _catalog.Add(workflow);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => sut.StartAsync(workflow, 1, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.JournalWriteFailed);
        mailsSent.ShouldBe(0);
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
    }

    #endregion

    #region WaitForApprovalAsync

    // A workflow that swallows the suspension would go on without a decision and pay a refund
    // nobody approved; the run must still wait, and the next step must not run.
    [Fact]
    public async Task WaitForApprovalAsync_WhenTheWorkflowCatchesTheSuspension_ShouldStillLeaveTheRunWaiting()
    {
        // Arrange
        var refundsPaid = 0;
        var workflow = new DelegateWorkflow<int, int>("impatient-refund", async (context, _, token) =>
        {
            try
            {
                await context.WaitForApprovalAsync("approve-refund", "Refund 25 EUR for order-1.", TimeSpan.FromHours(1), token);
            }
            catch (WorkflowSuspendedException)
            {
                // Carries on as if the refund had been approved.
            }

            await context.StepAsync("pay-refund", _ =>
            {
                refundsPaid++;
                return Task.CompletedTask;
            }, token);

            return refundsPaid;
        });
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, 1, TestToken);

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Waiting);
        refundsPaid.ShouldBe(0);
    }

    // A deadline of zero or less would expire before anybody could decide.
    [Fact]
    public async Task WaitForApprovalAsync_GivenNoTimeToDecide_ShouldFailTheRunWithArgumentOutOfRangeException()
    {
        // Arrange
        var workflow = new DelegateWorkflow<int, int>("rushed-refund", async (context, _, token) =>
        {
            await context.WaitForApprovalAsync("approve-refund", "Refund 25 EUR for order-1.", TimeSpan.Zero, token);
            return 1;
        });
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, 1, TestToken);

        // Assert
        var run = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Failed);
        run.Error.ShouldNotBeNull().Type.ShouldBe(typeof(ArgumentOutOfRangeException).FullName);
    }

    // A host whose lease ended must not ask a person: the next host that claims the run asks, with a
    // deadline that starts then.
    [Fact]
    public async Task WaitForApprovalAsync_WhenTheLeaseEnded_ShouldNotStoreTheApproval()
    {
        // Arrange
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, bool>("approving", async (context, _, token) =>
        {
            if (runId == Guid.Empty)
            {
                runId = context.RunId;
                EndTheLeaseWithoutATimer();
            }

            return await context.WaitForApprovalAsync("approve", "Refund 25 EUR?", TimeSpan.FromHours(1), token) is ApprovalDecision.Approved;
        });
        _catalog.Add(workflow);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.StartAsync(workflow, 1, TestToken));
        var afterTheEnd = await _journal.GetStepsAsync(runId, TestToken);
        var run = await _sut.ResumeAsync(runId, TestToken);

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        afterTheEnd.ShouldBeEmpty();
        run.Status.ShouldBe(RunStatus.Waiting);
    }

    #endregion

    #region CallToolAsync

    // The case the milestone exists for: the charge went through but its answer was lost. The
    // check must find the charge, so the card is charged exactly once.
    [Fact]
    public async Task CallToolAsync_GivenAPaymentThatTimesOutAfterCharging_ShouldCheckInsteadOfChargingAgain()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.Checkable) { Failure = PaymentFailure.TimeOutAfterCharging };
        var workflow = CreatePaymentWorkflow(tool);

        // Act
        var runId = await _sut.StartAsync(workflow, s_payment, TestToken);

        // Assert
        var run = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Completed);
        var charge = tool.Charges.ShouldHaveSingleItem();
        run.OutputJson.ShouldBe(JsonSerializer.Serialize(charge));
        tool.Calls.ShouldHaveSingleItem().IdempotencyKey.ShouldBe($"{runId}:{FakePaymentTool.ToolName}");
        tool.Checks.ShouldHaveSingleItem().IdempotencyKey.ShouldBe(charge.IdempotencyKey);
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldHaveSingleItem().Status.ShouldBe(StepStatus.Completed);
    }

    // A check that finds no charge proves that the call did not take effect. The step fails, and
    // the tool is not called again behind the workflow's back.
    [Fact]
    public async Task CallToolAsync_GivenAPaymentThatTimesOutBeforeCharging_ShouldFailTheStepWithoutChargingAgain()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.Checkable) { Failure = PaymentFailure.TimeOutBeforeCharging };
        var workflow = CreatePaymentWorkflow(tool);

        // Act
        var runId = await _sut.StartAsync(workflow, s_payment, TestToken);

        // Assert
        var run = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Failed);
        run.Error.ShouldNotBeNull().Message.ShouldContain("did not take effect");
        tool.Calls.ShouldHaveSingleItem();
        tool.Charges.ShouldBeEmpty();
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldHaveSingleItem().Status.ShouldBe(StepStatus.Failed);
    }

    // A check that cannot tell leaves the outcome unknown; only a person may decide, so the run
    // stops instead of charging again.
    [Fact]
    public async Task CallToolAsync_GivenACheckThatCannotTell_ShouldStopTheRunWithAnUnknownOutcome()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.Checkable) { Failure = PaymentFailure.TimeOutAfterCharging, CheckCannotTell = true };
        var workflow = CreatePaymentWorkflow(tool);

        // Act
        var runId = await _sut.StartAsync(workflow, s_payment, TestToken);

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.OutcomeUnknown);
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldHaveSingleItem().Status.ShouldBe(StepStatus.OutcomeUnknown);
        tool.Calls.ShouldHaveSingleItem();
    }

    // A check is a read, so it is retried within its budget; once the budget is spent, the
    // outcome is still unknown and the run stops.
    [Fact]
    public async Task CallToolAsync_GivenACheckThatKeepsFailing_ShouldRetryItAndStopTheRunWithAnUnknownOutcome()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.Checkable with { CheckBudget = s_quickBudget }) { Failure = PaymentFailure.TimeOutAfterCharging, CheckFails = true };
        var workflow = CreatePaymentWorkflow(tool);

        // Act
        var runId = await _sut.StartAsync(workflow, s_payment, TestToken);

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.OutcomeUnknown);
        tool.Checks.Count.ShouldBe(s_quickBudget.MaxAttempts);
        tool.Calls.ShouldHaveSingleItem();
    }

    // A tool that is never retried has no check, even when it implements one: its unknown outcome
    // stops the run at once.
    [Fact]
    public async Task CallToolAsync_GivenANeverRetriedToolThatTimesOut_ShouldStopTheRunWithoutACheck()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.NeverRetried) { Failure = PaymentFailure.TimeOutAfterCharging };
        var workflow = CreatePaymentWorkflow(tool);

        // Act
        var runId = await _sut.StartAsync(workflow, s_payment, TestToken);

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.OutcomeUnknown);
        tool.Checks.ShouldBeEmpty();
        tool.Charges.ShouldHaveSingleItem();
    }

    // A rejection is a certain answer: the step fails at once, without a retry or a check.
    [Fact]
    public async Task CallToolAsync_GivenARejectedPayment_ShouldFailTheStepWithoutACheck()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.Checkable) { Failure = PaymentFailure.Reject };
        var workflow = CreatePaymentWorkflow(tool);

        // Act
        var runId = await _sut.StartAsync(workflow, s_payment, TestToken);

        // Assert
        var run = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Failed);
        run.Error.ShouldNotBeNull().Type.ShouldBe(typeof(ToolRejectedException).FullName);
        tool.Checks.ShouldBeEmpty();
    }

    // A host that stops in the middle of a charge leaves only the started record. The resume must
    // check the charge instead of charging again.
    [Fact]
    public async Task CallToolAsync_WhenTheHostStopsDuringTheCall_ShouldCheckOnResumeInsteadOfChargingAgain()
    {
        // Arrange
        using var host = new CancellationTokenSource();
        var tool = new FakePaymentTool(ToolPolicy.Checkable) { Failure = PaymentFailure.TimeOutAfterCharging, StopHostAfterCharging = host };
        var workflow = CreatePaymentWorkflow(tool);
        await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, s_payment, host.Token));

        // Act
        var run = await _sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        tool.Calls.ShouldHaveSingleItem();
        tool.Charges.ShouldHaveSingleItem();
        tool.Checks.ShouldHaveSingleItem();
    }

    // A store that fails after the charge leaves the started record as well, and the resume must
    // settle it the same way.
    [Fact]
    public async Task CallToolAsync_WhenTheStoreFailsToRecordTheOutcome_ShouldCheckOnResumeInsteadOfChargingAgain()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.FailNextCompletionOf(FakePaymentTool.ToolName);
        var sut = new WorkflowRunner(journal, _catalog, _timeProvider, NullLogger<WorkflowRunner>.Instance);
        var tool = new FakePaymentTool(ToolPolicy.Checkable);
        var workflow = CreatePaymentWorkflow(tool);
        await Should.ThrowAsync<AgentLedgerException>(() => sut.StartAsync(workflow, s_payment, TestToken));

        // Act
        var run = await sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        tool.Calls.ShouldHaveSingleItem();
        tool.Charges.ShouldHaveSingleItem();
    }

    // A finished call is replayed from the journal like any other step, so a later stop never
    // charges the card again.
    [Fact]
    public async Task CallToolAsync_AfterAResume_ShouldReturnTheRecordedOutputWithoutCallingAgain()
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep: 0);
        var tool = new FakePaymentTool(ToolPolicy.Checkable);
        var workflow = new DelegateWorkflow<PaymentRequest, PaymentReceipt>("paying-and-notifying", async (context, input, token) =>
        {
            _lastRunId = context.RunId;
            var receipt = await context.CallToolAsync(tool, input, token);
            await context.StepAsync("send-receipt", stepToken =>
            {
                crashPlan.CrashIfDue(0, stepToken);
                return Task.FromResult(true);
            }, token);

            return receipt;
        });
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, s_payment, crashPlan.HostStopping));

        // Act
        var run = await _sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        tool.Calls.ShouldHaveSingleItem();
        tool.Checks.ShouldBeEmpty();
    }

    // A workflow that gives up waiting cancels the token of the step; the call may have taken
    // effect all the same, so the check must still run instead of leaving it to a person.
    [Fact]
    public async Task CallToolAsync_WhenTheStepTokenEndsTheCall_ShouldStillRunTheCheck()
    {
        // Arrange
        using var stepCancellation = new CancellationTokenSource();
        var tool = new FakePaymentTool(ToolPolicy.Checkable) { Failure = PaymentFailure.Hang };
        var workflow = new DelegateWorkflow<PaymentRequest, PaymentReceipt>("impatient", (context, input, _) =>
            context.CallToolAsync(tool, input, stepCancellation.Token));
        _catalog.Add(workflow);
        var start = _sut.StartAsync(workflow, s_payment, TestToken);
        await tool.Called;

        // Act
        await stepCancellation.CancelAsync();
        var runId = await start;

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Failed);
        tool.Checks.ShouldHaveSingleItem();
        tool.Charges.ShouldBeEmpty();
    }

    // A workflow that swallows an unknown outcome would report a run as completed although nobody
    // knows whether the card was charged; the run must still end with the unknown outcome.
    [Fact]
    public async Task CallToolAsync_WhenTheWorkflowCatchesAnUnknownOutcome_ShouldStillStopTheRunWithIt()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.NeverRetried) { Failure = PaymentFailure.TimeOutAfterCharging };
        var workflow = new DelegateWorkflow<PaymentRequest, string>("swallowing", async (context, input, token) =>
        {
            try
            {
                await context.CallToolAsync(tool, input, token);
            }
            catch (ToolOutcomeUnknownException)
            {
                return "carried on";
            }

            return "charged";
        });
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, s_payment, TestToken);

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.OutcomeUnknown);
    }

    // A workflow that wraps an unknown outcome in another exception would turn it into a certain
    // failure; the run must still end with the unknown outcome.
    [Fact]
    public async Task CallToolAsync_WhenTheWorkflowWrapsAnUnknownOutcome_ShouldStillStopTheRunWithIt()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.NeverRetried) { Failure = PaymentFailure.TimeOutAfterCharging };
        var workflow = new DelegateWorkflow<PaymentRequest, PaymentReceipt>("wrapping", async (context, input, token) =>
        {
            try
            {
                return await context.CallToolAsync(tool, input, token);
            }
            catch (ToolOutcomeUnknownException exception)
            {
                throw new InvalidOperationException("The payment step did not finish.", exception);
            }
        });
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, s_payment, TestToken);

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.OutcomeUnknown);
    }

    // A workflow that goes on after an unknown outcome would act on a payment nobody can confirm,
    // so the next step must not run.
    [Fact]
    public async Task CallToolAsync_WhenTheWorkflowGoesOnAfterAnUnknownOutcome_ShouldRefuseTheNextStep()
    {
        // Arrange
        var receiptsSent = 0;
        var tool = new FakePaymentTool(ToolPolicy.NeverRetried) { Failure = PaymentFailure.TimeOutAfterCharging };
        var workflow = new DelegateWorkflow<PaymentRequest, int>("going-on", async (context, input, token) =>
        {
            try
            {
                await context.CallToolAsync(tool, input, token);
            }
            catch (ToolOutcomeUnknownException)
            {
                // Carries on as if the payment had failed.
            }

            await context.StepAsync("send-receipt", _ =>
            {
                receiptsSent++;
                return Task.CompletedTask;
            }, token);

            return receiptsSent;
        });
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, s_payment, TestToken);

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.OutcomeUnknown);
        receiptsSent.ShouldBe(0);
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldHaveSingleItem();
    }

    // A call that took effect but whose output cannot be stored must not look failed: a failed step
    // invites another call, so the run stops with an unknown outcome.
    [Fact]
    public async Task CallToolAsync_GivenAnOutputThatCannotBeStored_ShouldStopTheRunWithAnUnknownOutcome()
    {
        // Arrange
        var calls = 0;
        var tool = new DelegateTool<string, OrderNode>("create-order", ToolPolicy.NeverRetried, (orderId, _, _) =>
        {
            calls++;
            var order = new OrderNode(orderId);
            order.Next = order;
            return Task.FromResult(order);
        });
        var workflow = new DelegateWorkflow<string, OrderNode>("creating", (context, input, token) => context.CallToolAsync(tool, input, token));
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, "order-1", TestToken);

        // Assert
        var run = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.OutcomeUnknown);
        run.Error.ShouldNotBeNull().Message.ShouldContain("took effect");
        (await _journal.GetStepsAsync(runId, TestToken)).ShouldHaveSingleItem().Status.ShouldBe(StepStatus.OutcomeUnknown);
        calls.ShouldBe(1);
    }

    // The call answered and its output is in the journal, so its outcome is known: no person has to
    // settle it, and the tool must never be called again, whatever the type of the output can read.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CallToolAsync_GivenAnOutputThatCannotBeReadBack_ShouldRecordItAndNeverCallAgain(bool foundByTheCheck)
    {
        // Arrange
        var tool = new OrderTool<IOrder>(orderId => new Order(orderId)) { LosesItsAnswer = foundByTheCheck };
        var workflow = new DelegateWorkflow<string, string>("creating", async (context, input, token) =>
        {
            _lastRunId = context.RunId;
            return (await context.CallToolAsync(tool, input, token)).OrderId;
        });
        _catalog.Add(workflow);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.StartAsync(workflow, "order-1", TestToken));
        var status = (await _journal.GetRunAsync(_lastRunId, TestToken)).ShouldNotBeNull().Status;
        var step = (await _journal.GetStepsAsync(_lastRunId, TestToken)).ShouldHaveSingleItem();
        var resumeException = await Should.ThrowAsync<AgentLedgerException>(() => _sut.ResumeAsync(_lastRunId, TestToken));
        var fixedTool = new OrderTool<Order>(orderId => new Order(orderId));
        _catalog.Add(new DelegateWorkflow<string, string>("creating", async (context, input, token) => (await context.CallToolAsync(fixedTool, input, token)).OrderId));
        var run = await _sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        resumeException.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        status.ShouldBe(RunStatus.Running);
        step.Status.ShouldBe(StepStatus.Completed);
        step.ResultJson.ShouldBe("""{"OrderId":"order-1"}""");
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize("order-1"));
        (tool.Calls + fixedTool.Calls).ShouldBe(1);
    }

    // A call that hangs would keep a run busy for ever; the timeout of the budget ends it, and for
    // a tool that is never retried the outcome is then unknown.
    [Fact]
    public async Task CallToolAsync_GivenACallThatHangs_ShouldTimeOutIntoAnUnknownOutcome()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.NeverRetried) { Failure = PaymentFailure.Hang };
        var workflow = CreatePaymentWorkflow(tool);
        var start = CreateRunnerWithALongLease().StartAsync(workflow, s_payment, TestToken);
        await tool.Called;

        // Act
        _timeProvider.Advance(RetryBudget.SingleAttempt.AttemptTimeout);
        var runId = await start;

        // Assert
        var run = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.OutcomeUnknown);
        run.Error.ShouldNotBeNull().Type.ShouldBe(typeof(TimeoutRejectedException).FullName);
    }

    // The case of issue #3 with a real timeout: the charge goes through, the answer never comes,
    // and the timeout of the budget ends the call. The check must find the charge.
    [Fact]
    public async Task CallToolAsync_GivenAPaymentThatHangsAfterCharging_ShouldTimeOutAndFindTheChargeByTheCheck()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.Checkable) { Failure = PaymentFailure.HangAfterCharging };
        var workflow = CreatePaymentWorkflow(tool);
        var start = CreateRunnerWithALongLease().StartAsync(workflow, s_payment, TestToken);
        await tool.Called;

        // Act
        _timeProvider.Advance(RetryBudget.SingleAttempt.AttemptTimeout);
        var runId = await start;

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Completed);
        tool.Charges.ShouldHaveSingleItem();
        tool.Checks.ShouldHaveSingleItem();
    }

    // A tool that ignores its token would hold the run for ever; the timeout must end the wait
    // anyway, and the check settles the abandoned call.
    [Fact]
    public async Task CallToolAsync_GivenACallThatIgnoresItsToken_ShouldStillTimeOut()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.Checkable) { Failure = PaymentFailure.HangAfterCharging, IgnoresToken = true };
        var workflow = CreatePaymentWorkflow(tool);
        var start = CreateRunnerWithALongLease().StartAsync(workflow, s_payment, TestToken);
        await tool.Called;

        // Act
        _timeProvider.Advance(RetryBudget.SingleAttempt.AttemptTimeout);

        // A real-time limit, so a regression fails the test instead of hanging it.
        var runId = await start.WaitAsync(TimeSpan.FromSeconds(30), TestToken);

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Completed);
        tool.Charges.ShouldHaveSingleItem();
        tool.Checks.ShouldHaveSingleItem();
    }

    // A never-retried call cut off by a stopping host has no check; the resume must stop the run
    // with an unknown outcome instead of charging again.
    [Fact]
    public async Task CallToolAsync_WhenTheHostStopsDuringANeverRetriedCall_ShouldStopTheRunOnResumeWithoutCallingAgain()
    {
        // Arrange
        using var host = new CancellationTokenSource();
        var tool = new FakePaymentTool(ToolPolicy.NeverRetried) { Failure = PaymentFailure.TimeOutAfterCharging, StopHostAfterCharging = host };
        var workflow = CreatePaymentWorkflow(tool);
        await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, s_payment, host.Token));

        // Act
        var run = await _sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.OutcomeUnknown);
        tool.Calls.ShouldHaveSingleItem();
        tool.Checks.ShouldBeEmpty();
    }

    // The store can fail right after the check answered. The started record stays, so the resume
    // must check again and reach the same answer, without a second call.
    [Theory]
    [InlineData(PaymentFailure.TimeOutAfterCharging, RunStatus.Completed)]
    [InlineData(PaymentFailure.TimeOutBeforeCharging, RunStatus.Failed)]
    public async Task CallToolAsync_WhenTheStoreFailsToRecordWhatTheCheckFound_ShouldCheckAgainOnResume(PaymentFailure failure, RunStatus expectedStatus)
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.FailNextCompletionOf(FakePaymentTool.ToolName);
        var sut = new WorkflowRunner(journal, _catalog, _timeProvider, NullLogger<WorkflowRunner>.Instance);
        var tool = new FakePaymentTool(ToolPolicy.Checkable) { Failure = failure };
        var workflow = CreatePaymentWorkflow(tool);
        await Should.ThrowAsync<AgentLedgerException>(() => sut.StartAsync(workflow, s_payment, TestToken));

        // Act
        var run = await sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(expectedStatus);
        tool.Calls.ShouldHaveSingleItem();
        tool.Checks.Count.ShouldBe(2);
    }

    // The store can fail after the step recorded its unknown outcome but before the run did; the
    // resume must end the run with the recorded outcome instead of calling the tool.
    [Fact]
    public async Task CallToolAsync_GivenARecordedUnknownOutcomeOfARunningRun_ShouldStopTheRunOnResumeWithoutCalling()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.FailNextUpdateTo(RunStatus.OutcomeUnknown);
        var sut = new WorkflowRunner(journal, _catalog, _timeProvider, NullLogger<WorkflowRunner>.Instance);
        var tool = new FakePaymentTool(ToolPolicy.NeverRetried) { Failure = PaymentFailure.TimeOutAfterCharging };
        var workflow = CreatePaymentWorkflow(tool);
        await Should.ThrowAsync<AgentLedgerException>(() => sut.StartAsync(workflow, s_payment, TestToken));

        // Act
        var run = await sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.OutcomeUnknown);
        tool.Calls.ShouldHaveSingleItem();
    }

    // A check with a bug that answers nothing cannot settle the call; the outcome stays unknown.
    [Fact]
    public async Task CallToolAsync_GivenACheckThatAnswersNothing_ShouldStopTheRunWithAnUnknownOutcome()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.Checkable) { Failure = PaymentFailure.TimeOutAfterCharging, CheckAnswersNull = true };
        var workflow = CreatePaymentWorkflow(tool);

        // Act
        var runId = await _sut.StartAsync(workflow, s_payment, TestToken);

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.OutcomeUnknown);
        tool.Checks.ShouldHaveSingleItem();
    }

    // A check budget without time would end every check before it starts; the mistake must surface
    // before the first charge.
    [Fact]
    public async Task CallToolAsync_GivenACheckBudgetWithoutTime_ShouldThrowToolPolicyInvalidBeforeCalling()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.Checkable with { CheckBudget = s_quickBudget with { AttemptTimeout = TimeSpan.Zero } });
        var workflow = CreatePaymentWorkflow(tool);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.StartAsync(workflow, s_payment, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.ToolPolicyInvalid);
        tool.Calls.ShouldBeEmpty();
    }

    // A rejection is certain even for a tool that is safe to retry; asking again would get the same
    // answer.
    [Fact]
    public async Task CallToolAsync_GivenASafeToRetryToolThatIsRejected_ShouldFailWithoutRetrying()
    {
        // Arrange
        var attempts = 0;
        var tool = new DelegateTool<string, string>("look-up-order", ToolPolicy.SafeToRetry with { Budget = s_quickBudget }, (_, _, _) =>
        {
            attempts++;
            throw new ToolRejectedException("The order does not exist.");
        });
        var workflow = new DelegateWorkflow<string, string>("looking-up", (context, input, token) => context.CallToolAsync(tool, input, token));
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, "order-1", TestToken);

        // Assert
        var run = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Failed);
        run.Error.ShouldNotBeNull().Type.ShouldBe(typeof(ToolRejectedException).FullName);
        attempts.ShouldBe(1);
    }

    // A read that fails for a moment should not fail the run; the budget gives it more attempts,
    // with the same idempotency key and a growing attempt number.
    [Fact]
    public async Task CallToolAsync_GivenASafeToRetryToolThatFailsTwice_ShouldSucceedWithinItsBudget()
    {
        // Arrange
        var attempts = new List<int>();
        var tool = new DelegateTool<string, string>("look-up-order", ToolPolicy.SafeToRetry with { Budget = s_quickBudget }, (orderId, call, _) =>
        {
            attempts.Add(call.Attempt);
            return call.Attempt < 3
                ? throw new HttpRequestException("The order service is unavailable.")
                : Task.FromResult($"order {orderId}");
        });
        var workflow = new DelegateWorkflow<string, string>("looking-up", (context, input, token) => context.CallToolAsync(tool, input, token));
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, "order-1", TestToken);

        // Assert
        var run = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize("order order-1"));
        attempts.ShouldBe([1, 2, 3]);
    }

    // A budget is a limit: once it is spent, the step fails with the error of the last attempt.
    [Fact]
    public async Task CallToolAsync_GivenASafeToRetryToolThatKeepsFailing_ShouldFailTheStepAfterItsBudget()
    {
        // Arrange
        var attempts = 0;
        var tool = new DelegateTool<string, string>("look-up-order", ToolPolicy.SafeToRetry with { Budget = s_quickBudget }, (_, _, _) =>
        {
            attempts++;
            throw new HttpRequestException("The order service is unavailable.");
        });
        var workflow = new DelegateWorkflow<string, string>("looking-up", (context, input, token) => context.CallToolAsync(tool, input, token));
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, "order-1", TestToken);

        // Assert
        var run = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Failed);
        run.Error.ShouldNotBeNull().Type.ShouldBe(typeof(HttpRequestException).FullName);
        attempts.ShouldBe(s_quickBudget.MaxAttempts);
    }

    // A budget of several attempts on a tool that is not safe to retry contradicts itself; the
    // mistake must surface before the first charge.
    [Fact]
    public async Task CallToolAsync_GivenANeverRetriedToolWithRetries_ShouldThrowToolPolicyInvalidBeforeCalling()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.NeverRetried with { Budget = s_quickBudget });
        var workflow = CreatePaymentWorkflow(tool);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.StartAsync(workflow, s_payment, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.ToolPolicyInvalid);
        tool.Calls.ShouldBeEmpty();
    }

    // A checkable tool without a check could never settle an unknown outcome.
    [Fact]
    public async Task CallToolAsync_GivenACheckableToolWithoutACheck_ShouldThrowToolCheckMissing()
    {
        // Arrange
        var tool = new DelegateTool<string, string>("refund", ToolPolicy.Checkable, (input, _, _) => Task.FromResult(input));
        var workflow = new DelegateWorkflow<string, string>("refunding", (context, input, token) => context.CallToolAsync(tool, input, token));
        _catalog.Add(workflow);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.StartAsync(workflow, "order-1", TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.ToolCheckMissing);
    }

    // The lease can end in the middle of a payment, while the store does not answer. The call must be
    // let go then, and the next host must find the charge by the check instead of paying again.
    [Fact]
    public async Task CallToolAsync_WhenTheLeaseExpiresDuringTheCall_ShouldBeCheckedByTheNextHostAndNotCalledAgain()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);
        journal.HangRenewals();
        var host = new WorkflowRunner(journal, _catalog, _timeProvider, NullLogger<WorkflowRunner>.Instance);

        // A timeout far beyond the lease, so only the end of the lease can end the call.
        var policy = ToolPolicy.Checkable with { Budget = RetryBudget.SingleAttempt with { AttemptTimeout = TimeSpan.FromHours(1) } };
        var tool = new FakePaymentTool(policy) { Failure = PaymentFailure.HangAfterCharging };
        var workflow = CreatePaymentWorkflow(tool);
        var start = host.StartAsync(workflow, s_payment, TestToken);
        await tool.Called;

        // Act
        // Up to half an hour on the fake clock, with a pause in real time after each step, so the
        // runner sets its next timer before the clock goes on.
        for (var step = 0; step < 360 && !start.IsCompleted; step++)
        {
            _timeProvider.Advance(TimeSpan.FromSeconds(5));
            await Task.WhenAny(start, Task.Delay(TimeSpan.FromMilliseconds(15), TestToken));
        }

        start.IsCompleted.ShouldBeTrue("The call was not let go.");
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => start);
        var run = await _sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        run.Status.ShouldBe(RunStatus.Completed);
        tool.Calls.ShouldHaveSingleItem();
        tool.Charges.ShouldHaveSingleItem();
        tool.Checks.ShouldHaveSingleItem();
    }

    // The store can take longer to write the started record than the lease lasts. The record passes
    // the check of the fencing token as long as nobody claimed the run, so only the clock can stop a
    // payment that the next host may settle at the same moment.
    [Fact]
    public async Task CallToolAsync_WhenTheStartedRecordOutlivesTheLease_ShouldNotCallTheTool()
    {
        // Arrange
        var journal = new FaultyJournalStore(_journal);

        // Moves the time without firing a timer, so only the check before the call can stop it.
        journal.AfterNextAppendOf(FakePaymentTool.ToolName, () => _timeProvider.AdjustTime(s_startTime.AddSeconds(31)));
        var host = new WorkflowRunner(journal, _catalog, _timeProvider, NullLogger<WorkflowRunner>.Instance);
        var tool = new FakePaymentTool(ToolPolicy.Checkable);
        var workflow = CreatePaymentWorkflow(tool);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => host.StartAsync(workflow, s_payment, TestToken));
        var afterTheEnd = (await _journal.GetStepsAsync(_lastRunId, TestToken)).ShouldHaveSingleItem();
        await _sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        afterTheEnd.Status.ShouldBe(StepStatus.Started);
        tool.Calls.ShouldBeEmpty();
        tool.Checks.ShouldHaveSingleItem();
    }

    // A started record that is written after the end of the lease says that a payment may have been made.
    // For a tool that has no check the next host would stop the run with an unknown outcome, although
    // nobody called the tool.
    [Fact]
    public async Task CallToolAsync_WhenTheLeaseEndedBeforeAnUnsafeCall_ShouldLeaveNoStartedRecord()
    {
        // Arrange
        var tool = new FakePaymentTool(ToolPolicy.NeverRetried);
        var endedRunId = Guid.Empty;
        var workflow = CreatePaymentWorkflow(tool, beforeEachCall: () =>
        {
            if (_lastRunId != endedRunId)
            {
                endedRunId = _lastRunId;
                EndTheLeaseWithoutATimer();
            }
        });

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.StartAsync(workflow, s_payment, TestToken));
        var afterTheEnd = await _journal.GetStepsAsync(_lastRunId, TestToken);
        var run = await _sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        afterTheEnd.ShouldBeEmpty();
        run.Status.ShouldBe(RunStatus.Completed);
        tool.Calls.ShouldHaveSingleItem();
    }

    // Another host may hold the run already and settle the same call, so a host whose lease ended must
    // leave the check to it.
    [Fact]
    public async Task CallToolAsync_WhenTheLeaseEndedBeforeACheck_ShouldLeaveTheCheckToTheNextHost()
    {
        // Arrange
        using var hostStopping = new CancellationTokenSource();
        var tool = new FakePaymentTool(ToolPolicy.Checkable) { Failure = PaymentFailure.TimeOutAfterCharging, StopHostAfterCharging = hostStopping };
        var executions = 0;
        var workflow = CreatePaymentWorkflow(tool, beforeEachCall: () =>
        {
            if (++executions == 2)
            {
                EndTheLeaseWithoutATimer();
            }
        });
        await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, s_payment, hostStopping.Token));

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.ResumeAsync(_lastRunId, TestToken));
        var checksAfterTheEnd = tool.Checks.Count;
        var run = await _sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
        checksAfterTheEnd.ShouldBe(0);
        run.Status.ShouldBe(RunStatus.Completed);
        tool.Checks.ShouldHaveSingleItem();
        tool.Charges.ShouldHaveSingleItem();
    }

    // A payment whose id never reaches the journal could not be found again, so the tool must not be
    // called at all, and no started record may say that it was.
    [Theory]
    [InlineData(ToolSafety.SafeToRetry)]
    [InlineData(ToolSafety.NeverRetried)]
    public async Task CallToolAsync_GivenAnOutputWithFieldsThatJsonLeavesOut_ShouldNotCallTheTool(ToolSafety safety)
    {
        // Arrange
        var calls = 0;
        var policy = safety is ToolSafety.SafeToRetry ? ToolPolicy.SafeToRetry : ToolPolicy.NeverRetried;
        var tool = new DelegateTool<PaymentRequest, List<PaymentWithAField>>("charge-card", policy, (_, _, _) =>
        {
            calls++;
            return Task.FromResult<List<PaymentWithAField>>([new PaymentWithAField { PaymentId = "payment-1" }]);
        });
        var workflow = new DelegateWorkflow<PaymentRequest, int>("paying-with-a-field", async (context, input, token) =>
        {
            _lastRunId = context.RunId;
            return (await context.CallToolAsync(tool, input, token)).Count;
        });
        _catalog.Add(workflow);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.StartAsync(workflow, s_payment, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        calls.ShouldBe(0);
        (await _journal.GetStepsAsync(_lastRunId, TestToken)).ShouldBeEmpty();
        (await _journal.GetRunAsync(_lastRunId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
    }

    // A tool or a chat client that breaks the rules is a mistake in the code, which a deployment
    // fixes. A workflow that catches everything must not complete the run with a fallback first.
    [Theory]
    [InlineData(ErrorCodes.ToolPolicyInvalid)]
    [InlineData(ErrorCodes.ToolCheckMissing)]
    [InlineData(ErrorCodes.ChatClientInvokesFunctions)]
    public async Task CallToolAsync_WhenTheWorkflowCatchesAMistakeInItsCode_ShouldKeepTheRunRunning(string errorCode)
    {
        // Arrange
        using var functionInvokingClient = new FunctionInvokingChatClient(new FakeChatClient());
        var retriedPayment = new FakePaymentTool(ToolPolicy.NeverRetried with { Budget = s_quickBudget });
        var paymentWithoutACheck = new DelegateTool<PaymentRequest, PaymentReceipt>("charge-card", ToolPolicy.Checkable, (_, _, _) => throw new InvalidOperationException("Never called."));
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<PaymentRequest, string>("falling-back", async (context, input, token) =>
        {
            runId = context.RunId;
            try
            {
                switch (errorCode)
                {
                    case ErrorCodes.ToolPolicyInvalid:
                        await context.CallToolAsync(retriedPayment, input, token);
                        break;
                    case ErrorCodes.ToolCheckMissing:
                        await context.CallToolAsync(paymentWithoutACheck, input, token);
                        break;
                    default:
                        await context.CallModelAsync("read-request", functionInvokingClient, [new ChatMessage(ChatRole.User, "Refund order-1.")], cancellationToken: token);
                        break;
                }

                return "called";
            }
            catch (Exception)
            {
                return "fallback";
            }
        });
        _catalog.Add(workflow);

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.StartAsync(workflow, s_payment, TestToken));

        // Assert
        exception.ErrorCode.ShouldBe(errorCode);
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
    }

    #endregion

    #region CallModelAsync

    // A resumed run must not pay again for the finished part of the run: the response of a
    // finished model call comes from the journal, with the tool requests of the model intact.
    [Fact]
    public async Task CallModelAsync_AfterAResume_ShouldReturnTheRecordedResponseWithoutAskingTheModelAgain()
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep: 0);
        var chatClient = new FakeChatClient().Answer(new ChatResponse(new ChatMessage(ChatRole.Assistant,
        [
            new TextContent("The order qualifies for a refund."),
            new FunctionCallContent("call-1", "refund", new Dictionary<string, object?> { ["orderId"] = "order-1" })
        ])));
        var workflow = new DelegateWorkflow<string, string>("reading-request", async (context, input, token) =>
        {
            _lastRunId = context.RunId;
            var response = await context.CallModelAsync("read-request", chatClient, [new ChatMessage(ChatRole.User, input)], cancellationToken: token);
            await context.StepAsync("after-the-model", stepToken =>
            {
                crashPlan.CrashIfDue(0, stepToken);
                return Task.FromResult(true);
            }, token);

            var toolRequest = response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Single();
            return $"{response.Text}|{toolRequest.Name}|{toolRequest.Arguments?["orderId"]}";
        });
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, "Please refund order-1.", crashPlan.HostStopping));

        // Act
        var run = await _sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize("The order qualifies for a refund.|refund|order-1"));
        chatClient.Requests.ShouldBe(1);
    }

    // A step that became a model call while a run was unfinished used to resume with a response without
    // messages, and the workflow went on as if the model had said nothing.
    [Fact]
    public async Task CallModelAsync_GivenARecordedResultOfAnotherStep_ShouldThrowStepResultUnreadableAndNotAskTheModel()
    {
        // Arrange
        var runId = Guid.CreateVersion7(s_startTime);
        await _journal.CreateRunAsync(new WorkflowRun { RunId = runId, WorkflowName = "asking", InputJson = "1", Status = RunStatus.Running, CreatedAt = s_startTime, UpdatedAt = s_startTime }, cancellationToken: TestToken);
        await _journal.AppendStepAsync(new StepRecord { RunId = runId, Sequence = 0, Name = "read-request", Status = StepStatus.Completed, ResultJson = """{"OrderId":"order-1"}""", StartedAt = s_startTime, CompletedAt = s_startTime }, fencingToken: 0, TestToken);
        var chatClient = new FakeChatClient().Answer("Refund approved.");
        _catalog.Add(new DelegateWorkflow<int, string>("asking", async (context, _, token) =>
            (await context.CallModelAsync("read-request", chatClient, [new ChatMessage(ChatRole.User, "Refund order-1?")], cancellationToken: token)).Text));

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.ResumeAsync(runId, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Running);
        chatClient.Requests.ShouldBe(0);
    }

    // The arguments of a tool request read back as JsonElement on a replay. The first attempt must
    // see the same types, or the workflow could take another branch after a resume.
    [Fact]
    public async Task CallModelAsync_GivenANumericArgument_ShouldReturnTheSameTypesOnEveryAttempt()
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep: 0);
        var argumentTypes = new List<string>();
        var chatClient = new FakeChatClient().Answer(new ChatResponse(new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent("call-1", "refund", new Dictionary<string, object?> { ["amount"] = 25 })])));
        var workflow = new DelegateWorkflow<string, int>("reading-amount", async (context, input, token) =>
        {
            _lastRunId = context.RunId;
            var response = await context.CallModelAsync("read-request", chatClient, [new ChatMessage(ChatRole.User, input)], cancellationToken: token);
            var amount = response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Single().Arguments!["amount"];
            argumentTypes.Add(amount!.GetType().Name);
            await context.StepAsync("after-the-model", stepToken =>
            {
                crashPlan.CrashIfDue(0, stepToken);
                return Task.FromResult(true);
            }, token);

            return argumentTypes.Count;
        });
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, "Please refund order-1.", crashPlan.HostStopping));

        // Act
        await _sut.ResumeAsync(_lastRunId, TestToken);

        // Assert
        argumentTypes.ShouldBe([nameof(JsonElement), nameof(JsonElement)]);
    }

    // A rate limit or a 5xx of the provider passes; a model call is safe to retry, so the budget
    // asks again.
    [Fact]
    public async Task CallModelAsync_GivenAProviderThatFailsOnce_ShouldAskAgainWithinTheBudget()
    {
        // Arrange
        var chatClient = new FakeChatClient().Fail(new HttpRequestException("Too many requests.")).Answer("Refund approved.");
        var workflow = new DelegateWorkflow<string, string>("asking", async (context, input, token) =>
            (await context.CallModelAsync("ask", chatClient, [new ChatMessage(ChatRole.User, input)], budget: s_quickBudget, cancellationToken: token)).Text);
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, "Refund order-1?", TestToken);

        // Assert
        var run = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize("Refund approved."));
        chatClient.Requests.ShouldBe(2);
    }

    // A 4xx answer is the same on every attempt, so asking again only costs time; a request
    // timeout and a rate limit pass, so they are asked again.
    [Theory]
    [InlineData(HttpStatusCode.BadRequest, 1, RunStatus.Failed)]
    [InlineData(HttpStatusCode.Unauthorized, 1, RunStatus.Failed)]
    [InlineData(HttpStatusCode.RequestTimeout, 2, RunStatus.Completed)]
    [InlineData(HttpStatusCode.TooManyRequests, 2, RunStatus.Completed)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 2, RunStatus.Completed)]
    public async Task CallModelAsync_GivenAnHttpFailure_ShouldAskAgainOnlyWhenTheAnswerCanChange(HttpStatusCode statusCode, int expectedRequests, RunStatus expectedStatus)
    {
        // Arrange
        var chatClient = new FakeChatClient()
            .Fail(new HttpRequestException("The provider refused the request.", inner: null, statusCode))
            .Answer("Refund approved.");
        var workflow = new DelegateWorkflow<string, string>("asking", async (context, input, token) =>
            (await context.CallModelAsync("ask", chatClient, [new ChatMessage(ChatRole.User, input)], budget: s_quickBudget, cancellationToken: token)).Text);
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, "Refund order-1?", TestToken);

        // Assert
        (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(expectedStatus);
        chatClient.Requests.ShouldBe(expectedRequests);
    }

    // A budget without an attempt cannot be applied; the mistake must surface before the model is
    // asked.
    [Fact]
    public async Task CallModelAsync_GivenABudgetWithoutAttempts_ShouldThrowToolPolicyInvalid()
    {
        // Arrange
        var chatClient = new FakeChatClient().Answer("Refund approved.");
        var workflow = new DelegateWorkflow<string, string>("asking", async (context, input, token) =>
            (await context.CallModelAsync("ask", chatClient, [new ChatMessage(ChatRole.User, input)], budget: s_quickBudget with { MaxAttempts = 0 }, cancellationToken: token)).Text);
        _catalog.Add(workflow);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.StartAsync(workflow, "Refund order-1?", TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.ToolPolicyInvalid);
        chatClient.Requests.ShouldBe(0);
    }

    // A client that invokes functions would run the tools of the model inside one step, and again
    // after every crash; the call must be refused before anything runs.
    [Fact]
    public async Task CallModelAsync_GivenAClientThatInvokesFunctions_ShouldThrowChatClientInvokesFunctions()
    {
        // Arrange
        var innerClient = new FakeChatClient().Answer("Refund approved.");
        using var chatClient = new ChatClientBuilder(innerClient).UseFunctionInvocation().Build();
        var workflow = new DelegateWorkflow<string, string>("asking", async (context, input, token) =>
            (await context.CallModelAsync("ask", chatClient, [new ChatMessage(ChatRole.User, input)], cancellationToken: token)).Text);
        _catalog.Add(workflow);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.StartAsync(workflow, "Refund order-1?", TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.ChatClientInvokesFunctions);
        innerClient.Requests.ShouldBe(0);
    }

    // A client that the check cannot recognise may still have run functions. Its response shows
    // it, and the step fails instead of asking again, because the tools ran already.
    [Fact]
    public async Task CallModelAsync_GivenAResponseWithFunctionResults_ShouldFailTheStep()
    {
        // Arrange
        var chatClient = new FakeChatClient().Answer(new ChatResponse(
        [
            new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("call-1", "refund")]),
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent("call-1", "refunded")]),
            new ChatMessage(ChatRole.Assistant, "The refund is done.")
        ]));
        var workflow = new DelegateWorkflow<string, string>("asking", async (context, input, token) =>
            (await context.CallModelAsync("ask", chatClient, [new ChatMessage(ChatRole.User, input)], cancellationToken: token)).Text);
        _catalog.Add(workflow);

        // Act
        var runId = await _sut.StartAsync(workflow, "Refund order-1?", TestToken);

        // Assert
        var run = (await _journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull();
        run.Status.ShouldBe(RunStatus.Failed);
        run.Error.ShouldNotBeNull().Message.ShouldContain("function results");
        chatClient.Requests.ShouldBe(1);
    }

    #endregion

    #region GetUtcNowAsync

    // The clock moves on between attempts; the workflow must still see the time of its first
    // attempt, or a resumed run could take a different branch.
    [Fact]
    public async Task GetUtcNowAsync_AfterAResume_ShouldReturnTheRecordedTime()
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep: 0);
        var runId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, DateTimeOffset>("timed", async (context, _, token) =>
        {
            runId = context.RunId;
            var now = await context.GetUtcNowAsync(token);
            await context.StepAsync("after-the-clock", stepToken =>
            {
                crashPlan.CrashIfDue(0, stepToken);
                return Task.FromResult(true);
            }, token);

            return now;
        });
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, 1, crashPlan.HostStopping));
        _timeProvider.Advance(TimeSpan.FromHours(1));

        // Act
        var run = await _sut.ResumeAsync(runId, TestToken);

        // Assert
        run.OutputJson.ShouldBe(JsonSerializer.Serialize(s_startTime));
    }

    #endregion

    #region NewIdAsync

    // An id created before the stop is often stored elsewhere already; the resumed run must reuse
    // it instead of creating a second one.
    [Fact]
    public async Task NewIdAsync_AfterAResume_ShouldReturnTheRecordedId()
    {
        // Arrange
        using var crashPlan = new CrashPlan(crashBeforeStep: 0);
        var runId = Guid.Empty;
        var firstAttemptId = Guid.Empty;
        var workflow = new DelegateWorkflow<int, Guid>("identified", async (context, _, token) =>
        {
            runId = context.RunId;
            var id = await context.NewIdAsync(token);
            if (firstAttemptId == Guid.Empty)
            {
                firstAttemptId = id;
            }

            await context.StepAsync("after-the-id", stepToken =>
            {
                crashPlan.CrashIfDue(0, stepToken);
                return Task.FromResult(true);
            }, token);

            return id;
        });
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => _sut.StartAsync(workflow, 1, crashPlan.HostStopping));
        _timeProvider.Advance(TimeSpan.FromHours(1));

        // Act
        var run = await _sut.ResumeAsync(runId, TestToken);

        // Assert
        run.OutputJson.ShouldBe(JsonSerializer.Serialize(firstAttemptId));
    }

    #endregion

    // An output that refers to itself, which JSON cannot store.
    private sealed class OrderNode(string orderId)
    {
        public string OrderId { get; } = orderId;

        public OrderNode? Next { get; set; }
    }

    private sealed record RenamedPrice
    {
        public decimal Total { get; init; }
    }

    private sealed record RenamedPriceThatKeepsTheName
    {
        [JsonPropertyName("Amount")]
        public decimal Total { get; init; }
    }

    // JSON writes a value of this type, but cannot create one when it reads it back.
    private interface IOrder
    {
        string OrderId { get; }
    }

    private sealed record Order(string OrderId) : IOrder;

    private sealed class PaymentWithAField
    {
        public string? PaymentId;
    }

    // Creates an order once. A call that loses its answer times out, and the check finds the order.
    private sealed class OrderTool<TOrder>(Func<string, TOrder> create) : ICheckableTool<string, TOrder>
    {
        public string Name => "create-order";

        public ToolPolicy Policy => ToolPolicy.Checkable;

        public bool LosesItsAnswer { get; init; }

        public int Calls { get; private set; }

        public Task<TOrder> InvokeAsync(string input, ToolCall call, CancellationToken cancellationToken = default)
        {
            Calls++;

            return LosesItsAnswer
                ? throw new TimeoutException("The shop did not answer in time.")
                : Task.FromResult(create(input));
        }

        public Task<ToolCheck<TOrder>> CheckAsync(string input, ToolCall call, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<ToolCheck<TOrder>>(new ToolCheck<TOrder>.Done(create(input)));
        }
    }

    // For the tests that move the clock by the whole timeout of a call at once: the timeout is as long
    // as the default lease, so the jump would end the lease before a heartbeat could renew it.
    private WorkflowRunner CreateRunnerWithALongLease()
    {
        return new WorkflowRunner(_journal, _catalog, _timeProvider, NullLogger<WorkflowRunner>.Instance, new WorkflowRunnerOptions { LeaseDuration = TimeSpan.FromMinutes(5) });
    }

    // Moves the clock past the end of a default lease and fires no timer, as after a pause of the
    // process: the token of the run is not cancelled yet, so only a look at the clock can stop it.
    private void EndTheLeaseWithoutATimer()
    {
        _timeProvider.AdjustTime(_timeProvider.GetUtcNow().AddSeconds(31));
    }

    // A workflow that charges one order with the tool, and remembers the id of its run, so a test
    // can resume a run whose start was stopped before it returned the id.
    private DelegateWorkflow<PaymentRequest, PaymentReceipt> CreatePaymentWorkflow(FakePaymentTool tool, Action? beforeEachCall = null)
    {
        var workflow = new DelegateWorkflow<PaymentRequest, PaymentReceipt>("paying", async (context, input, token) =>
        {
            _lastRunId = context.RunId;
            beforeEachCall?.Invoke();
            return await context.CallToolAsync(tool, input, token);
        });
        _catalog.Add(workflow);

        return workflow;
    }
}
