using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.Stores;

namespace AgentLedger.Core.Tests.Stores;

public class InMemoryJournalStoreTests
{
    private static readonly Guid s_runId = Guid.Parse("019c0a00-0000-7000-8000-000000000001");
    private static readonly DateTimeOffset s_startedAt = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private readonly InMemoryJournalStore _sut = new();

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    #region AppendStepAsync

    // Two writers that both believe they own the run must not both record a step at one position;
    // the second one has to learn that it lost.
    [Fact]
    public async Task AppendStepAsync_GivenATakenPosition_ShouldThrowStepPositionTaken()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), TestToken);
        await _sut.AppendStepAsync(CreateStep(sequence: 0, name: "first"), TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.AppendStepAsync(CreateStep(sequence: 0, name: "other"), TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.StepPositionTaken);
    }

    // A gap in the journal would make every later replay read the wrong step for a position.
    [Fact]
    public async Task AppendStepAsync_GivenAPositionAfterAGap_ShouldThrowStepOutOfOrder()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.AppendStepAsync(CreateStep(sequence: 1, name: "second"), TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.StepOutOfOrder);
    }

    // A step of a run that does not exist points to a bug in the caller, not to an empty journal.
    [Fact]
    public async Task AppendStepAsync_GivenAnUnknownRun_ShouldThrowRunNotFound()
    {
        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.AppendStepAsync(CreateStep(sequence: 0, name: "first"), TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.RunNotFound);
    }

    // Writers that append at the same moment must still be told apart: the check and the append run
    // under one lock, so exactly one writer records the step and every other one loses.
    [Fact]
    public async Task AppendStepAsync_GivenConcurrentWritersAtOnePosition_ShouldLetExactlyOneWin()
    {
        // Arrange
        const int writerCount = 16;
        await _sut.CreateRunAsync(CreateRun(), TestToken);

        // Act
        var results = await Task.WhenAll(Enumerable.Range(0, writerCount).Select(index => Task.Run(() => TryAppendAsync($"writer-{index}"), TestToken)));

        // Assert
        results.Count(won => won).ShouldBe(1);
        (await _sut.GetStepsAsync(s_runId, TestToken)).ShouldHaveSingleItem();
    }

    #endregion

    #region GetStepsAsync

    // The replay reads steps by position, so they must come back in the order they were written.
    [Fact]
    public async Task GetStepsAsync_GivenRecordedSteps_ShouldReturnThemInSequence()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), TestToken);
        await _sut.AppendStepAsync(CreateStep(sequence: 0, name: "first"), TestToken);
        await _sut.AppendStepAsync(CreateStep(sequence: 1, name: "second"), TestToken);

        // Act
        var steps = await _sut.GetStepsAsync(s_runId, TestToken);

        // Assert
        steps.Select(step => step.Name).ShouldBe(["first", "second"]);
    }

    // The caller may hold on to the list while the run goes on; later steps must not show up in it.
    [Fact]
    public async Task GetStepsAsync_AfterAnotherAppend_ShouldKeepTheReturnedListUnchanged()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), TestToken);
        await _sut.AppendStepAsync(CreateStep(sequence: 0, name: "first"), TestToken);
        var steps = await _sut.GetStepsAsync(s_runId, TestToken);

        // Act
        await _sut.AppendStepAsync(CreateStep(sequence: 1, name: "second"), TestToken);

        // Assert
        steps.Count.ShouldBe(1);
    }

    #endregion

    #region UpdateRunAsync

    // Updating a run that was never created would silently lose the update.
    [Fact]
    public async Task UpdateRunAsync_GivenAnUnknownRun_ShouldThrowRunNotFound()
    {
        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.UpdateRunAsync(CreateRun(), TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.RunNotFound);
    }

    #endregion

    #region CompleteStepAsync

    // The outcome of a call that is not safe to retry replaces its started record at the same
    // position, so the replay finds the outcome where the call was.
    [Fact]
    public async Task CompleteStepAsync_GivenAStartedStep_ShouldReplaceItWithItsOutcome()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), TestToken);
        await _sut.AppendStepAsync(CreateStartedStep(sequence: 0, name: "charge"), TestToken);

        // Act
        await _sut.CompleteStepAsync(CreateStep(sequence: 0, name: "charge"), TestToken);

        // Assert
        var step = (await _sut.GetStepsAsync(s_runId, TestToken)).ShouldHaveSingleItem();
        step.Status.ShouldBe(StepStatus.Completed);
    }

    // A step that has its outcome already was completed by another writer; a second outcome would
    // overwrite the first one.
    [Fact]
    public async Task CompleteStepAsync_GivenAStepThatHasItsOutcome_ShouldThrowStepNotStarted()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), TestToken);
        await _sut.AppendStepAsync(CreateStep(sequence: 0, name: "charge"), TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.CompleteStepAsync(CreateStep(sequence: 0, name: "charge"), TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.StepNotStarted);
    }

    // An outcome for a position without a started step, or for another step name, belongs to a
    // call that the journal does not hold.
    [Theory]
    [InlineData(0, "refund")]
    [InlineData(1, "charge")]
    public async Task CompleteStepAsync_GivenAnotherNameOrPosition_ShouldThrowStepNotStarted(int sequence, string name)
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), TestToken);
        await _sut.AppendStepAsync(CreateStartedStep(sequence: 0, name: "charge"), TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.CompleteStepAsync(CreateStep(sequence, name), TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.StepNotStarted);
    }

    // An outcome for a run that does not exist points to a bug in the caller.
    [Fact]
    public async Task CompleteStepAsync_GivenAnUnknownRun_ShouldThrowRunNotFound()
    {
        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.CompleteStepAsync(CreateStep(sequence: 0, name: "charge"), TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.RunNotFound);
    }

    #endregion

    private static WorkflowRun CreateRun()
    {
        return new WorkflowRun { RunId = s_runId, WorkflowName = "counting", InputJson = "3", Status = RunStatus.Running, CreatedAt = s_startedAt, UpdatedAt = s_startedAt };
    }

    private static StepRecord CreateStep(int sequence, string name)
    {
        return new StepRecord { RunId = s_runId, Sequence = sequence, Name = name, Status = StepStatus.Completed, ResultJson = "1", StartedAt = s_startedAt, CompletedAt = s_startedAt };
    }

    private static StepRecord CreateStartedStep(int sequence, string name)
    {
        return new StepRecord { RunId = s_runId, Sequence = sequence, Name = name, Status = StepStatus.Started, StartedAt = s_startedAt };
    }

    // Appends a step at position 0 and returns whether this writer recorded it.
    private async Task<bool> TryAppendAsync(string name)
    {
        try
        {
            await _sut.AppendStepAsync(CreateStep(sequence: 0, name), TestToken);
            return true;
        }
        catch (AgentLedgerException exception) when (exception.ErrorCode == ErrorCodes.StepPositionTaken)
        {
            return false;
        }
    }
}
