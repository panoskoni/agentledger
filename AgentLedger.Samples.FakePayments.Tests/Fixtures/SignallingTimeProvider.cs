using Microsoft.Extensions.Time.Testing;

namespace AgentLedger.Samples.FakePayments.Tests.Fixtures;

/// <summary>
/// A fake clock that tells a test when the code under test started to wait on it, so the test moves
/// the clock only then and never sleeps itself.
/// </summary>
internal sealed class SignallingTimeProvider(DateTimeOffset startTime) : FakeTimeProvider(startTime)
{
    private readonly TaskCompletionSource<TimeSpan> _firstWait = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Completes with the length of the first wait once it began.
    /// </summary>
    public Task<TimeSpan> FirstWait => _firstWait.Task;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        _firstWait.TrySetResult(dueTime);

        return timer;
    }
}
