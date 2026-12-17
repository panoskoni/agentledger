using Microsoft.Extensions.Time.Testing;

namespace AgentLedger.Core.Tests.Fakes;

/// <summary>
/// A fake clock that says when a timer was set on it, and whose time of day can move without the
/// timestamp.
/// </summary>
/// <remarks>
/// - Code that waits in a loop sets its next timer on another thread. A test that moved the clock
///   before that would set the timer to fire too late and hang, so it waits for each timer first.
/// - The timestamp of <see cref="FakeTimeProvider"/> follows its time of day, also in
///   <see cref="FakeTimeProvider.AdjustTime"/>, so the difference between the two is kept here.
/// </remarks>
internal sealed class WatchedTimeProvider(DateTimeOffset startTime) : FakeTimeProvider(startTime)
{
    // A real-time limit, so a timer that is never set fails the test instead of hanging it.
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);

    private readonly Lock _lock = new();
    private readonly List<TimeSpan> _timers = [];
    private TaskCompletionSource _timerSet = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TimeSpan _timeOfDayOffset = TimeSpan.Zero;

    public override DateTimeOffset GetUtcNow()
    {
        return base.GetUtcNow() + _timeOfDayOffset;
    }

    public override long GetTimestamp()
    {
        // The base class derives the timestamp from GetUtcNow, in ticks, so the offset comes out again.
        return base.GetTimestamp() - _timeOfDayOffset.Ticks;
    }

    /// <summary>
    /// Moves the time of day only: forward as after a suspended machine woke up, or back as after a
    /// correction of the clock. The timestamp stays, and no timer fires.
    /// </summary>
    public void MoveTimeOfDay(TimeSpan offset)
    {
        _timeOfDayOffset += offset;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        lock (_lock)
        {
            _timers.Add(dueTime);
            _timerSet.TrySetResult();
        }

        return timer;
    }

    /// <summary>
    /// Waits until a timer with this due time was set, and moves the clock by it.
    /// </summary>
    public async Task AdvanceByTimerAsync(TimeSpan dueTime, CancellationToken cancellationToken)
    {
        while (true)
        {
            Task timerSet;
            lock (_lock)
            {
                if (_timers.Remove(dueTime))
                {
                    break;
                }

                if (_timerSet.Task.IsCompleted)
                {
                    _timerSet = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                timerSet = _timerSet.Task;
            }

            await timerSet.WaitAsync(s_limit, cancellationToken);
        }

        Advance(dueTime);
    }
}
