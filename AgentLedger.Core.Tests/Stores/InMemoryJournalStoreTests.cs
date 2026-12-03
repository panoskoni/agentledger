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

    private static WorkflowRun CreateRun()
    {
        return new WorkflowRun(s_runId, "counting", "3", RunStatus.Running, OutputJson: null, Error: null, s_startedAt, s_startedAt);
    }

    private static StepRecord CreateStep(int sequence, string name)
    {
        return new StepRecord(s_runId, sequence, name, StepStatus.Completed, "1", Error: null, s_startedAt, s_startedAt);
    }
}
