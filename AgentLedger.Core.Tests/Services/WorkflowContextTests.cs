using System.Text.Json;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.CommonTests.Fakes;
using AgentLedger.CommonTests.Workflows;
using AgentLedger.Core.Services;
using AgentLedger.Core.Stores;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace AgentLedger.Core.Tests.Services;

// The context is internal, so these tests drive it through the runner, the way a workflow sees it.
public class WorkflowContextTests
{
    private static readonly DateTimeOffset s_startTime = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private readonly InMemoryJournalStore _journal = new();
    private readonly FakeTimeProvider _timeProvider = new(s_startTime);
    private readonly DictionaryWorkflowCatalog _catalog = new();
    private readonly WorkflowRunner _sut;

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public WorkflowContextTests()
    {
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
        await _sut.StartAsync(workflow, 1, host.Token);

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
        await _journal.CreateRunAsync(new WorkflowRun(runId, "typed", "1", RunStatus.Running, OutputJson: null, Error: null, s_startTime, s_startTime), TestToken);
        await _journal.AppendStepAsync(new StepRecord(runId, 0, "look-up-order", StepStatus.Completed, "\"ORDER-1\"", Error: null, s_startTime, s_startTime), TestToken);
        _catalog.Add(new DelegateWorkflow<int, int>("typed", async (context, _, token) =>
            await context.StepAsync("look-up-order", _ => Task.FromResult(42), token)));

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.ResumeAsync(runId, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.StepResultUnreadable);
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
}
