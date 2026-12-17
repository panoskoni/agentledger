using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.Helpers;
using AgentLedger.Core.Options;
using Microsoft.Extensions.Logging;

namespace AgentLedger.Core.Services;

/// <summary>
/// Renews the lease on a run while this host executes it, and ends the work when the lease ends.
/// </summary>
/// <remarks>
/// - The store decides by its clock when another host may claim the run; this class decides by the
///   clocks of this host when the work stops. The two clocks are never compared. The local lease
///   counts from the moment before the store was asked, and the store grants its lease after that
///   moment, so the local one ends first.
/// - No new step and no call of a tool that is not safe to retry starts once the local lease ended:
///   those places read the clock with <see cref="ThrowIfEnded"/>. Work in flight stops when the
///   timer of the loop cancels <see cref="Ended"/>, so at about the end of the lease.
/// - One loop does both, and it is never held up by a store that does not answer, because every
///   renewal is waited for only as long as the lease lasts. A store that blocks the thread instead of
///   returning its task would hold it up; then only the checks by the clock are left.
/// </remarks>
internal sealed class LeaseKeeper : IAsyncDisposable
{
    private readonly RunLease _lease;
    private readonly IJournalStore _journal;
    private readonly TimeProvider _timeProvider;
    private readonly WorkflowRunnerOptions _options;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _ended = new();
    private readonly CancellationTokenSource _disposing = new();
    private readonly Task _keeping;

    // The moment before the store was asked for the lease it granted last.
    private volatile HostMoment _askedAt;

    // Never reset: work that was told once that the lease is over has stopped, also when a renewal
    // that was still on its way succeeds afterwards.
    private volatile bool _hasEnded;

    /// <param name="lease">The lease as the store granted it.</param>
    /// <param name="askedAt">The moment before the store was asked for it.</param>
    /// <param name="journal">The store that renews it.</param>
    /// <param name="timeProvider">The clocks of this host.</param>
    /// <param name="options">The duration of the lease and the interval of its renewals.</param>
    /// <param name="logger">Logs failed renewals and the end of the lease.</param>
    public LeaseKeeper(RunLease lease, HostMoment askedAt, IJournalStore journal, TimeProvider timeProvider, WorkflowRunnerOptions options, ILogger logger)
    {
        _lease = lease;
        _askedAt = askedAt;
        _journal = journal;
        _timeProvider = timeProvider;
        _options = options;
        _logger = logger;
        _keeping = KeepAsync(_disposing.Token);
    }

    /// <summary>
    /// Cancelled when the lease ends, to stop the work in flight.
    /// </summary>
    public CancellationToken Ended => _ended.Token;

    /// <summary>
    /// Whether the lease is over, by the clock and not only by <see cref="Ended"/>: after a pause of
    /// the process the work can go on before the timer fires.
    /// </summary>
    public bool HasEnded()
    {
        if (!_hasEnded && TimeLeft() <= TimeSpan.Zero)
        {
            _hasEnded = true;
        }

        return _hasEnded;
    }

    /// <exception cref="AgentLedgerException"><c>AGLS0301-01</c> when the lease is over.</exception>
    public void ThrowIfEnded()
    {
        if (HasEnded())
        {
            throw LeaseLost();
        }
    }

    /// <param name="innerException">What the end of the lease caused in the work, if anything.</param>
    public AgentLedgerException LeaseLost(Exception? innerException = null)
    {
        return new AgentLedgerException(
            ErrorCodes.LeaseLost,
            $"The lease of {_lease.Owner} on run {_lease.RunId} was lost: another host took it over, or it could not be renewed before it expired. The run goes on under the next host that claims it.",
            innerException);
    }

    /// <summary>
    /// Stops the renewals; the lease itself stays in the store until it is released or expires.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await CancelQuietlyAsync(_disposing);

        // The loop never replaces the outcome of the work.
        await _keeping.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _disposing.Dispose();
        _ended.Dispose();
    }

    private TimeSpan TimeLeft()
    {
        return _options.LeaseDuration - _askedAt.Elapsed(_timeProvider);
    }

    private async Task KeepAsync(CancellationToken disposing)
    {
        try
        {
            // Counted from the moment the lease was asked for, so a store that took long to answer
            // does not push the first renewal past the end of the lease.
            var untilRenewal = _options.HeartbeatInterval - _askedAt.Elapsed(_timeProvider);

            while (!HasEnded())
            {
                var timeLeft = TimeLeft();
                if (untilRenewal >= timeLeft)
                {
                    await DelayAsync(timeLeft, disposing);
                    continue;
                }

                await DelayAsync(untilRenewal, disposing);
                timeLeft = TimeLeft();
                if (timeLeft <= TimeSpan.Zero)
                {
                    continue;
                }

                var askedAt = HostMoment.Now(_timeProvider);
                RunLease? renewed;
                try
                {
                    renewed = await RenewAsync(Min(_options.HeartbeatInterval, timeLeft), disposing);
                }
                catch (Exception exception) when (!disposing.IsCancellationRequested)
                {
                    // A store that fails for a moment, also with a timeout that reads as a
                    // cancellation, is asked again while the lease lasts.
                    untilRenewal = RetryDelay();
                    _logger.LogWarning(exception, "The lease of {Owner} on run {RunId} could not be renewed; it ends in {TimeLeft}.", _lease.Owner, _lease.RunId, TimeLeft());
                    continue;
                }

                // A renewal that is confirmed after the lease ended, because this process was paused
                // meanwhile, does not bring it back: the work may have stopped already.
                if (renewed is null || HasEnded())
                {
                    break;
                }

                _askedAt = askedAt;
                untilRenewal = _options.HeartbeatInterval - askedAt.Elapsed(_timeProvider);
            }

            _hasEnded = true;
            _logger.LogWarning("The lease of {Owner} on run {RunId} was lost; this runner stops executing the run.", _lease.Owner, _lease.RunId);
            await CancelQuietlyAsync(_ended);
        }
        catch (OperationCanceledException) when (disposing.IsCancellationRequested)
        {
            // The work ended, so the lease needs no more renewals.
        }
        catch (Exception exception) when (!disposing.IsCancellationRequested)
        {
            // A loop that stops renewing would let the lease expire under work that goes on, so the
            // work stops as if the lease were lost.
            _hasEnded = true;
            _logger.LogError(exception, "The heartbeat of {Owner} on run {RunId} failed; this runner stops executing the run.", _lease.Owner, _lease.RunId);
            await CancelQuietlyAsync(_ended);
        }
    }

    // Half the time that is left, so the attempts come closer together towards the end of the lease;
    // never later than the next heartbeat would be, and not closer than a tenth of it, so a store
    // that is down is not flooded. With the defaults the attempts come after 10, 20, 25, 27.5, 28.75
    // and 29.75 seconds.
    private TimeSpan RetryDelay()
    {
        var delay = Min(TimeLeft() / 2, _options.HeartbeatInterval);
        var shortest = _options.HeartbeatInterval / 10;

        return delay > shortest ? delay : shortest;
    }

    // Asks the store to renew the lease and waits for the answer no longer than the timeout: one
    // heartbeat, after which a new attempt has a better chance than a connection that hangs, and
    // never longer than the lease lasts. The attempt is abandoned then, also when the store ignores
    // its token. One that still reaches the database only lengthens the lease in the store, and the
    // release at the end of the work ends it.
    private async Task<RunLease?> RenewAsync(TimeSpan timeout, CancellationToken disposing)
    {
        var attempt = new CancellationTokenSource();
        var renewal = _journal.RenewLeaseAsync(_lease, _options.LeaseDuration, attempt.Token);

        try
        {
            return await renewal.WaitAsync(WholeMilliseconds(timeout), _timeProvider, disposing);
        }
        finally
        {
            _ = EndAttemptAsync(renewal, attempt);
        }
    }

    // Not awaited by the loop, because a store can take its time to notice the cancellation. A late
    // failure is observed here, so it does not surface as an unobserved task exception.
    private async Task EndAttemptAsync(Task renewal, CancellationTokenSource attempt)
    {
        if (!renewal.IsCompleted)
        {
            await CancelQuietlyAsync(attempt);
        }

        await renewal.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        attempt.Dispose();
    }

    private Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        return delay > TimeSpan.Zero ? Task.Delay(WholeMilliseconds(delay), _timeProvider, cancellationToken) : Task.CompletedTask;
    }

    // Timers count whole milliseconds and cut the rest off; rounded up, so the loop does not wake up
    // just before the end of the lease and spin until it.
    private static TimeSpan WholeMilliseconds(TimeSpan duration)
    {
        return TimeSpan.FromMilliseconds(Math.Ceiling(duration.TotalMilliseconds));
    }

    private static TimeSpan Min(TimeSpan first, TimeSpan second)
    {
        return first < second ? first : second;
    }

    // The work and the store register callbacks on these tokens, and one that throws must neither
    // end the loop nor skip the release of the lease. This is also why no token here is cancelled
    // with CancelAfter: an exception of a callback would then end the process.
    private async Task CancelQuietlyAsync(CancellationTokenSource source)
    {
        try
        {
            await source.CancelAsync();
        }
        catch (AggregateException exception)
        {
            _logger.LogWarning(exception, "A cancellation callback of run {RunId} failed while {Owner} stopped working on it.", _lease.RunId, _lease.Owner);
        }
    }
}
