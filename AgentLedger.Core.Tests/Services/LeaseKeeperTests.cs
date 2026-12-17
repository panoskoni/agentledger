using System.Collections.Concurrent;
using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.Helpers;
using AgentLedger.Core.Options;
using AgentLedger.Core.Services;
using AgentLedger.Core.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace AgentLedger.Core.Tests.Services;

// The end of a lease to the millisecond, which the tests of the runner cannot see from outside.
public sealed class LeaseKeeperTests
{
    private static readonly DateTimeOffset s_startTime = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);
    private static readonly WorkflowRunnerOptions s_options = new();
    private static readonly RunLease s_lease = new()
    {
        RunId = Guid.Parse("019c0a00-0000-7000-8000-000000000001"),
        Owner = "this-host",
        FencingToken = 1,

        // Far from the clock of this host, because the keeper must never compare the two.
        ExpiresAt = s_startTime.AddYears(-1)
    };

    private readonly WatchedTimeProvider _timeProvider = new(s_startTime);
    private readonly IJournalStore _journal = Substitute.For<IJournalStore>();
    private readonly ConcurrentQueue<double> _attempts = [];
    private Func<Task<RunLease?>> _answer = () => Task.FromResult<RunLease?>(s_lease);

    public LeaseKeeperTests()
    {
        // Every renewal records when it was sent, in seconds, and gets the answer the test chose.
        _journal.RenewLeaseAsync(s_lease, s_options.LeaseDuration, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _attempts.Enqueue(SecondsSinceTheStart());
            return _answer();
        });
    }

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    #region Ended

    // A healthy store must keep the lease for as long as the work takes, far beyond one lease.
    [Fact]
    public async Task Ended_WhileTheStoreRenews_ShouldNotBeCancelled()
    {
        // Arrange
        await using var sut = CreateKeeper();

        // Act
        await AdvanceAsync(10, 10, 10, 10);
        await _timeProvider.AdvanceByTimerAsync(TimeSpan.FromSeconds(10), TestToken);

        // Assert
        sut.Ended.IsCancellationRequested.ShouldBeFalse();
        sut.HasEnded().ShouldBeFalse();
        _attempts.Take(4).ShouldBe([10, 20, 30, 40]);
    }

    // A store that is down for a moment must get as many chances as the lease allows, closer
    // together towards its end, and the work must stop when it ends and not at some later heartbeat.
    [Fact]
    public async Task Ended_WhenEveryRenewalFails_ShouldBeCancelledExactlyWhenTheLeaseEnds()
    {
        // Arrange
        _answer = () => throw new IOException("The connection to the database was lost.");
        await using var sut = CreateKeeper();

        // Act
        await AdvanceAsync(10, 10, 5, 2.5, 1.25, 1);
        sut.HasEnded().ShouldBeFalse();
        await AdvanceAsync(0.25);
        await WaitForTheEndAsync(sut);

        // Assert
        _attempts.ShouldBe([10, 20, 25, 27.5, 28.75, 29.75]);
        SecondsSinceTheStart().ShouldBe(30);
        sut.HasEnded().ShouldBeTrue();
    }

    // A connection that hangs never answers and may ignore its token. The loop must not wait for it
    // beyond a heartbeat, nor beyond the end of the lease.
    [Fact]
    public async Task Ended_WhenEveryRenewalHangs_ShouldBeCancelledExactlyWhenTheLeaseEnds()
    {
        // Arrange
        _answer = () => new TaskCompletionSource<RunLease?>().Task;
        await using var sut = CreateKeeper();

        // Act
        // The first heartbeat, the limit of its renewal, half of the time left, and the rest of it
        // as the limit of the second renewal.
        await AdvanceAsync(10, 10, 5, 5);
        await WaitForTheEndAsync(sut);

        // Assert
        _attempts.ShouldBe([10, 25]);
        SecondsSinceTheStart().ShouldBe(30);
    }

    // The lease counts from before the store was asked for it. A claim that the store answered late
    // leaves less of it, so a renewal that is overdue already must not wait for a whole heartbeat.
    [Fact]
    public async Task Ended_WhenTheClaimAnsweredLate_ShouldRenewAtOnce()
    {
        // Arrange
        var askedAt = HostMoment.Now(_timeProvider);
        _timeProvider.Advance(TimeSpan.FromSeconds(25));

        // Act
        await using var sut = CreateKeeper(askedAt);
        await AdvanceAsync(10);

        // Assert
        _attempts.First().ShouldBe(25);
        sut.HasEnded().ShouldBeFalse();
    }

    // A renewal that the store refuses means another host holds the run or will soon; the work must
    // stop then, however much of the local lease is left.
    [Fact]
    public async Task Ended_WhenTheStoreRefusesARenewal_ShouldBeCancelledAtOnce()
    {
        // Arrange
        _answer = () => Task.FromResult<RunLease?>(null);
        await using var sut = CreateKeeper();

        // Act
        await AdvanceAsync(10);
        await WaitForTheEndAsync(sut);

        // Assert
        SecondsSinceTheStart().ShouldBe(10);
        Should.Throw<AgentLedgerException>(sut.ThrowIfEnded).ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
    }

    // The work registers callbacks on the token. One that throws when a timer cancels it would end
    // the whole process, and with it every other run of the host.
    [Fact]
    public async Task Ended_WhenACallbackThrowsAtTheEndOfTheLease_ShouldStillEndTheLease()
    {
        // Arrange
        _answer = () => throw new IOException("The connection to the database was lost.");
        var sut = CreateKeeper();
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var registration = sut.Ended.Register(() =>
        {
            called.SetResult();
            throw new InvalidOperationException("The callback of a client failed.");
        });

        // Act
        await AdvanceAsync(10, 10, 5, 2.5, 1.25, 1, 0.25);
        await called.Task.WaitAsync(s_limit, TestToken);

        // Assert
        sut.HasEnded().ShouldBeTrue();
        await Should.NotThrowAsync(() => sut.DisposeAsync().AsTask().WaitAsync(s_limit, TestToken));
    }

    #endregion

    #region HasEnded

    // A machine that was suspended wakes up with timers that did not count the time, on the operating
    // systems whose timestamp stands still meanwhile. The time of day gives it away, and the next
    // step or payment must not start.
    [Fact]
    public async Task HasEnded_AfterTheHostWasSuspended_ShouldFollowTheTimeOfDay()
    {
        // Arrange
        await using var sut = CreateKeeper();

        // Act
        _timeProvider.MoveTimeOfDay(s_options.LeaseDuration);

        // Assert
        _attempts.ShouldBeEmpty();
        sut.HasEnded().ShouldBeTrue();
        Should.Throw<AgentLedgerException>(sut.ThrowIfEnded).ErrorCode.ShouldBe(ErrorCodes.LeaseLost);
    }

    // A time of day that is set back would make a lease look younger than it is; the timestamp does
    // not follow it.
    [Fact]
    public async Task HasEnded_AfterTheTimeOfDayWasSetBack_ShouldFollowTheTimestamp()
    {
        // Arrange
        _answer = () => new TaskCompletionSource<RunLease?>().Task;
        await using var sut = CreateKeeper();
        _timeProvider.MoveTimeOfDay(TimeSpan.FromHours(-1));

        // Act
        _timeProvider.Advance(s_options.LeaseDuration);

        // Assert
        sut.HasEnded().ShouldBeTrue();
    }

    // Work that was told once that the lease is over has stopped already, so a renewal that the
    // process sees only after a pause must not bring the lease back.
    [Fact]
    public async Task HasEnded_WhenARenewalIsConfirmedAfterTheEnd_ShouldStayTrue()
    {
        // Arrange
        _answer = () =>
        {
            _timeProvider.MoveTimeOfDay(s_options.LeaseDuration);
            return Task.FromResult<RunLease?>(s_lease);
        };
        await using var sut = CreateKeeper();

        // Act
        await AdvanceAsync(10);
        await WaitForTheEndAsync(sut);

        // Assert
        sut.HasEnded().ShouldBeTrue();
        _attempts.ShouldHaveSingleItem();
    }

    // The renewal of the test above is as old as the lease itself when it is confirmed. One that was sent
    // shortly before the end is not, so its age does not show that the lease was over meanwhile.
    [Fact]
    public async Task HasEnded_WhenALateRenewalIsConfirmedAfterTheEnd_ShouldStayTrue()
    {
        // Arrange
        _answer = () =>
        {
            switch (_attempts.Count)
            {
                case < 3:
                    throw new IOException("The connection to the database was lost.");
                case 3:
                    // Sent after 25 of 30 seconds, and the answer arrives 10 seconds later.
                    _timeProvider.MoveTimeOfDay(TimeSpan.FromSeconds(10));
                    return Task.FromResult<RunLease?>(s_lease);
                default:
                    // Only a lease that came back asks again.
                    return new TaskCompletionSource<RunLease?>().Task;
            }
        };
        await using var sut = CreateKeeper();

        // Act
        await AdvanceAsync(10, 10, 5);
        await WaitForTheEndAsync(sut);

        // Assert
        sut.HasEnded().ShouldBeTrue();
        _attempts.ShouldBe([10, 20, 25]);
    }

    // The store grants a lease at some moment between the question and the answer. Counted from the
    // answer, the lease of this host would outlast the one in the store, and two hosts would work on
    // one run.
    [Fact]
    public async Task HasEnded_AfterARenewalThatAnsweredLate_ShouldCountFromBeforeTheRequest()
    {
        // Arrange
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource<RunLease?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _answer = () =>
        {
            // Only the first renewal is answered; the next one hangs.
            return sent.TrySetResult() ? answer.Task : new TaskCompletionSource<RunLease?>().Task;
        };
        await using var sut = CreateKeeper();
        await AdvanceAsync(10);
        await sent.Task.WaitAsync(s_limit, TestToken);
        _timeProvider.Advance(TimeSpan.FromSeconds(5));
        answer.SetResult(s_lease);

        // The timer of the next renewal shows that the keeper took the answer.
        await AdvanceAsync(5);

        // Act
        _timeProvider.MoveTimeOfDay(TimeSpan.FromSeconds(19.999));
        var justBefore = sut.HasEnded();
        _timeProvider.MoveTimeOfDay(TimeSpan.FromMilliseconds(1));

        // Assert
        justBefore.ShouldBeFalse();
        sut.HasEnded().ShouldBeTrue();
    }

    #endregion

    #region DisposeAsync

    // A run that finished while a renewal hangs must not wait for the store, or its caller would.
    [Fact]
    public async Task DisposeAsync_WhileARenewalHangs_ShouldNotWaitForIt()
    {
        // Arrange
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _answer = () =>
        {
            sent.SetResult();
            return new TaskCompletionSource<RunLease?>().Task;
        };
        var sut = CreateKeeper();
        await AdvanceAsync(10);
        await sent.Task.WaitAsync(s_limit, TestToken);

        // Act & Assert
        await Should.NotThrowAsync(() => sut.DisposeAsync().AsTask().WaitAsync(s_limit, TestToken));
    }

    #endregion

    private static async Task WaitForTheEndAsync(LeaseKeeper keeper)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var registration = keeper.Ended.Register(ended.SetResult);
        await ended.Task.WaitAsync(s_limit, TestToken);
    }

    private LeaseKeeper CreateKeeper(HostMoment? askedAt = null)
    {
        return new LeaseKeeper(s_lease, askedAt ?? HostMoment.Now(_timeProvider), _journal, _timeProvider, s_options, NullLogger.Instance);
    }

    // Moves the clock from one timer of the keeper to the next; each number of seconds is the timer
    // the keeper has to set at that point.
    private async Task AdvanceAsync(params double[] timers)
    {
        foreach (var seconds in timers)
        {
            await _timeProvider.AdvanceByTimerAsync(TimeSpan.FromSeconds(seconds), TestToken);
        }
    }

    private double SecondsSinceTheStart()
    {
        return (_timeProvider.GetUtcNow() - s_startTime).TotalSeconds;
    }
}
