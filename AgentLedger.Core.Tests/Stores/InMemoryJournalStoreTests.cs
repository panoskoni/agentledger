using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.Stores;
using Microsoft.Extensions.Time.Testing;

namespace AgentLedger.Core.Tests.Stores;

public class InMemoryJournalStoreTests
{
    private static readonly Guid s_runId = Guid.Parse("019c0a00-0000-7000-8000-000000000001");
    private static readonly Guid s_secondRunId = Guid.Parse("019c0a00-0000-7000-8000-000000000002");
    private static readonly Guid s_thirdRunId = Guid.Parse("019c0a00-0000-7000-8000-000000000003");
    private static readonly DateTimeOffset s_startedAt = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan s_leaseDuration = TimeSpan.FromSeconds(30);

    private readonly FakeTimeProvider _timeProvider = new(s_startedAt);
    private readonly InMemoryJournalStore _sut;

    public InMemoryJournalStoreTests()
    {
        _sut = new InMemoryJournalStore(_timeProvider);
    }

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    #region CreateRunAsync

    // A caller that creates a run a second time must learn that it exists, and the first run, its
    // lease included, must stay as it is, or the second caller would execute it as well.
    [Fact]
    public async Task CreateRunAsync_GivenAnIdThatExists_ShouldSayItExistsAndChangeNothing()
    {
        // Arrange
        var first = await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await _sut.AppendStepAsync(CreateStep(sequence: 0, name: "first"), fencingToken: 0, TestToken);

        // Act
        var second = await _sut.CreateRunAsync(CreateRun() with { InputJson = "5" }, cancellationToken: TestToken);

        // Assert
        first.ShouldBeOfType<RunCreation.Created>();
        second.ShouldBeOfType<RunCreation.AlreadyExists>();
        (await _sut.GetRunAsync(s_runId, TestToken)).ShouldBe(CreateRun());
        (await _sut.GetStepsAsync(s_runId, TestToken)).ShouldHaveSingleItem();
    }

    // A run that starts at once is stored with its lease, by the clock of the store, so no other
    // host can claim it in between.
    [Fact]
    public async Task CreateRunAsync_GivenALeaseRequest_ShouldGrantTheFirstLeaseByTheClockOfTheStore()
    {
        // Arrange
        _timeProvider.Advance(TimeSpan.FromMinutes(5));

        // Act
        var creation = await _sut.CreateRunAsync(CreateRun(), RequestOf("host-a"), TestToken);

        // Assert
        var lease = creation.ShouldBeOfType<RunCreation.Created>().Lease.ShouldNotBeNull();
        lease.ShouldBe(new RunLease { RunId = s_runId, Owner = "host-a", FencingToken = 1, ExpiresAt = s_startedAt.AddMinutes(5) + s_leaseDuration });
        (await _sut.TryClaimRunAsync(s_runId, RequestOf("host-b"), TestToken)).ShouldBeNull();
    }

    #endregion

    #region TryClaimRunAsync

    // A run that nobody holds can be claimed, and the claim gets the next fencing token.
    [Fact]
    public async Task TryClaimRunAsync_GivenARunWithoutALease_ShouldClaimItWithTheNextFencingToken()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);

        // Act
        var lease = await _sut.TryClaimRunAsync(s_runId, RequestOf("host-a"), TestToken);

        // Assert
        lease.ShouldNotBeNull().FencingToken.ShouldBe(1);
        lease.ExpiresAt.ShouldBe(s_startedAt + s_leaseDuration);
    }

    // A live lease keeps every other host away, or two hosts would execute the run at once.
    [Fact]
    public async Task TryClaimRunAsync_GivenALiveLease_ShouldReturnNull()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await _sut.TryClaimRunAsync(s_runId, RequestOf("host-a"), TestToken);

        _timeProvider.Advance(TimeSpan.FromSeconds(29));

        // Act
        var lease = await _sut.TryClaimRunAsync(s_runId, RequestOf("host-b"), TestToken);

        // Assert
        lease.ShouldBeNull();
    }

    // A host that crashed never releases its lease; once it expired, another host must be able to
    // take the run over, with a higher token.
    [Fact]
    public async Task TryClaimRunAsync_GivenAnExpiredLease_ShouldClaimItWithAHigherFencingToken()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await _sut.TryClaimRunAsync(s_runId, RequestOf("host-a"), TestToken);

        _timeProvider.Advance(s_leaseDuration);

        // Act
        var lease = await _sut.TryClaimRunAsync(s_runId, RequestOf("host-b"), TestToken);

        // Assert
        lease.ShouldNotBeNull().FencingToken.ShouldBe(2);
        lease.Owner.ShouldBe("host-b");
    }

    #endregion

    #region ClaimRunsAsync

    // A waiting run needs a host only once its deadline passed, to end it as expired; before that,
    // a resumer has nothing to do with it.
    [Fact]
    public async Task ClaimRunsAsync_GivenAWaitingRun_ShouldClaimItOnlyAfterItsDeadline()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun() with { Status = RunStatus.Waiting, WaitUntil = s_startedAt.AddHours(1) }, cancellationToken: TestToken);

        // Act
        var beforeTheDeadline = await _sut.ClaimRunsAsync(RequestOf("host-a"), s_startedAt.AddMinutes(59), maxCount: 10, TestToken);
        var afterTheDeadline = await _sut.ClaimRunsAsync(RequestOf("host-a"), s_startedAt.AddHours(1), maxCount: 10, TestToken);

        // Assert
        beforeTheDeadline.ShouldBeEmpty();
        afterTheDeadline.ShouldHaveSingleItem().RunId.ShouldBe(s_runId);
    }

    // A resumer must get the running runs nobody holds, least recently updated first and no more than it asked for;
    // a run under a live lease or a finished run is none of its business.
    [Fact]
    public async Task ClaimRunsAsync_ShouldClaimOnlyRunningRunsWithoutALiveLeaseUpToTheMaximum()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await _sut.CreateRunAsync(CreateRun() with { RunId = s_secondRunId, UpdatedAt = s_startedAt.AddSeconds(1) }, RequestOf("host-a"), TestToken);
        await _sut.CreateRunAsync(CreateRun() with { RunId = s_thirdRunId, Status = RunStatus.Completed }, cancellationToken: TestToken);

        // Act
        var first = await _sut.ClaimRunsAsync(RequestOf("host-b"), s_startedAt, maxCount: 1, TestToken);
        var second = await _sut.ClaimRunsAsync(RequestOf("host-b"), s_startedAt, maxCount: 10, TestToken);

        // Assert
        first.ShouldHaveSingleItem().RunId.ShouldBe(s_runId);
        second.ShouldBeEmpty();
    }

    // A resumer whose host clock runs ahead would take runs over that their hosts still execute;
    // only the clock of the store may end a lease.
    [Fact]
    public async Task ClaimRunsAsync_OnAHostWhoseClockIsAhead_ShouldLeaveALiveLeaseAlone()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), RequestOf("host-a"), TestToken);

        // Act
        var claimed = await _sut.ClaimRunsAsync(RequestOf("host-b"), s_startedAt.AddHours(1), maxCount: 10, TestToken);

        // Assert
        claimed.ShouldBeEmpty();
    }

    // A run that was claimed and given back, for example because it failed, must go behind the
    // runs that were not claimed since, or a run that fails on every resume would take every claim.
    [Fact]
    public async Task ClaimRunsAsync_GivenARunClaimedBefore_ShouldClaimItAfterTheOthers()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await _sut.CreateRunAsync(CreateRun() with { RunId = s_secondRunId, UpdatedAt = s_startedAt.AddSeconds(1) }, cancellationToken: TestToken);
        var firstClaim = (await _sut.ClaimRunsAsync(RequestOf("host-a"), s_startedAt.AddSeconds(10), maxCount: 1, TestToken)).ShouldHaveSingleItem();
        await _sut.ReleaseLeaseAsync(firstClaim, TestToken);

        // Act
        var secondClaim = await _sut.ClaimRunsAsync(RequestOf("host-a"), s_startedAt.AddSeconds(11), maxCount: 1, TestToken);

        // Assert
        firstClaim.RunId.ShouldBe(s_runId);
        secondClaim.ShouldHaveSingleItem().RunId.ShouldBe(s_secondRunId);
        (await _sut.GetRunAsync(s_runId, TestToken)).ShouldNotBeNull().UpdatedAt.ShouldBe(s_startedAt.AddSeconds(10));
    }

    #endregion

    #region RenewLeaseAsync

    // A host whose lease was taken over must learn it at its next heartbeat, so it stops.
    [Fact]
    public async Task RenewLeaseAsync_GivenALeaseThatWasTakenOver_ShouldReturnNull()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        var lease = (await _sut.TryClaimRunAsync(s_runId, RequestOf("host-a"), TestToken)).ShouldNotBeNull();
        _timeProvider.Advance(s_leaseDuration);
        await _sut.TryClaimRunAsync(s_runId, RequestOf("host-b"), TestToken);

        // Act
        var renewed = await _sut.RenewLeaseAsync(lease, s_leaseDuration, TestToken);

        // Assert
        renewed.ShouldBeNull();
    }

    // The host stopped working on the run when its lease expired, so a late renewal must not bring
    // the lease back, even when no other host claimed the run yet.
    [Fact]
    public async Task RenewLeaseAsync_GivenAnExpiredLease_ShouldReturnNull()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        var lease = (await _sut.TryClaimRunAsync(s_runId, RequestOf("host-a"), TestToken)).ShouldNotBeNull();
        _timeProvider.Advance(s_leaseDuration);

        // Act
        var renewed = await _sut.RenewLeaseAsync(lease, s_leaseDuration, TestToken);

        // Assert
        renewed.ShouldBeNull();
        (await _sut.TryClaimRunAsync(s_runId, RequestOf("host-b"), TestToken)).ShouldNotBeNull().FencingToken.ShouldBe(2);
    }

    #endregion

    #region ReleaseLeaseAsync

    // A host that finished with a run gives it up at once, so nobody waits for the lease to expire.
    [Fact]
    public async Task ReleaseLeaseAsync_GivenTheCurrentLease_ShouldLetAnotherHostClaimAtOnce()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        var lease = (await _sut.TryClaimRunAsync(s_runId, RequestOf("host-a"), TestToken)).ShouldNotBeNull();

        // Act
        await _sut.ReleaseLeaseAsync(lease, TestToken);

        // Assert
        (await _sut.TryClaimRunAsync(s_runId, RequestOf("host-b"), TestToken)).ShouldNotBeNull();
    }

    #endregion

    #region AppendStepAsync

    // The heart of fencing: a host whose lease was taken over, for example after a long pause, must
    // not write to the run any more, even if it does not know yet that it lost the lease.
    [Fact]
    public async Task AppendStepAsync_GivenAnOldFencingToken_ShouldThrowLeaseLost()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        var oldLease = (await _sut.TryClaimRunAsync(s_runId, RequestOf("host-a"), TestToken)).ShouldNotBeNull();
        _timeProvider.Advance(s_leaseDuration);
        await _sut.TryClaimRunAsync(s_runId, RequestOf("host-b"), TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.AppendStepAsync(CreateStep(sequence: 0, name: "first"), oldLease.FencingToken, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
    }

    // Two writers that both believe they own the run must not both record a step at one position;
    // the second one has to learn that it lost.
    [Fact]
    public async Task AppendStepAsync_GivenATakenPosition_ShouldThrowStepPositionTaken()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await _sut.AppendStepAsync(CreateStep(sequence: 0, name: "first"), fencingToken: 0, TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.AppendStepAsync(CreateStep(sequence: 0, name: "other"), fencingToken: 0, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.StepPositionTaken);
    }

    // A gap in the journal would make every later replay read the wrong step for a position.
    [Fact]
    public async Task AppendStepAsync_GivenAPositionAfterAGap_ShouldThrowStepOutOfOrder()
    {
        // Arrange
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.AppendStepAsync(CreateStep(sequence: 1, name: "second"), fencingToken: 0, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.StepOutOfOrder);
    }

    // A step of a run that does not exist points to a bug in the caller, not to an empty journal.
    [Fact]
    public async Task AppendStepAsync_GivenAnUnknownRun_ShouldThrowRunNotFound()
    {
        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.AppendStepAsync(CreateStep(sequence: 0, name: "first"), fencingToken: 0, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.RunNotFound);
    }

    // Writers that append at the same moment must still be told apart: the check and the append run
    // under one lock, so exactly one writer records the step and every other one loses.
    [Fact]
    public async Task AppendStepAsync_GivenConcurrentWritersAtOnePosition_ShouldLetExactlyOneWin()
    {
        // Arrange
        const int writerCount = 16;
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);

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
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await _sut.AppendStepAsync(CreateStep(sequence: 0, name: "first"), fencingToken: 0, TestToken);
        await _sut.AppendStepAsync(CreateStep(sequence: 1, name: "second"), fencingToken: 0, TestToken);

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
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await _sut.AppendStepAsync(CreateStep(sequence: 0, name: "first"), fencingToken: 0, TestToken);
        var steps = await _sut.GetStepsAsync(s_runId, TestToken);

        // Act
        await _sut.AppendStepAsync(CreateStep(sequence: 1, name: "second"), fencingToken: 0, TestToken);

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
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.UpdateRunAsync(CreateRun(), fencingToken: 0, TestToken));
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
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await _sut.AppendStepAsync(CreateStartedStep(sequence: 0, name: "charge"), fencingToken: 0, TestToken);

        // Act
        await _sut.CompleteStepAsync(CreateStep(sequence: 0, name: "charge"), fencingToken: 0, TestToken);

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
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await _sut.AppendStepAsync(CreateStep(sequence: 0, name: "charge"), fencingToken: 0, TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.CompleteStepAsync(CreateStep(sequence: 0, name: "charge"), fencingToken: 0, TestToken));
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
        await _sut.CreateRunAsync(CreateRun(), cancellationToken: TestToken);
        await _sut.AppendStepAsync(CreateStartedStep(sequence: 0, name: "charge"), fencingToken: 0, TestToken);

        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.CompleteStepAsync(CreateStep(sequence, name), fencingToken: 0, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.StepNotStarted);
    }

    // An outcome for a run that does not exist points to a bug in the caller.
    [Fact]
    public async Task CompleteStepAsync_GivenAnUnknownRun_ShouldThrowRunNotFound()
    {
        // Act & Assert
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => _sut.CompleteStepAsync(CreateStep(sequence: 0, name: "charge"), fencingToken: 0, TestToken));
        exception.ErrorCode.ShouldBe(ErrorCodes.RunNotFound);
    }

    #endregion

    private static WorkflowRun CreateRun()
    {
        return new WorkflowRun { RunId = s_runId, WorkflowName = "counting", InputJson = "3", Status = RunStatus.Running, CreatedAt = s_startedAt, UpdatedAt = s_startedAt };
    }

    private static LeaseRequest RequestOf(string owner)
    {
        return new LeaseRequest { Owner = owner, Duration = s_leaseDuration };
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
            await _sut.AppendStepAsync(CreateStep(sequence: 0, name), fencingToken: 0, TestToken);
            return true;
        }
        catch (AgentLedgerException exception) when (exception.ErrorCode == ErrorCodes.StepPositionTaken)
        {
            return false;
        }
    }
}
