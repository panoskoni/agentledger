using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Models;

namespace AgentLedger.CommonTests.Fakes;

/// <summary>
/// Passes every call to the store it wraps, except the writes a test chooses to fail, the way a
/// database fails for a moment.
/// </summary>
/// <remarks>
/// A chosen write fails once with an <see cref="IOException"/>; the next write of the same kind goes
/// through, as it would once the database is back.
/// </remarks>
public sealed class FaultyJournalStore(IJournalStore inner) : IJournalStore
{
    private readonly TaskCompletionSource<RunLease?> _renewalAttempted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _failingStepName;
    private string? _failingCompletionName;
    private RunStatus? _failingRunStatus;
    private Exception? _renewalFailure;
    private Action? _afterNextClaim;
    private bool _failNextClaim;

    /// <summary>
    /// Completes with the result of the first renewal of a lease, so a test can wait for a
    /// heartbeat after it moved the clock.
    /// </summary>
    public Task<RunLease?> FirstRenewal => _renewalAttempted.Task;

    /// <summary>
    /// Fails the next append of the step with this name.
    /// </summary>
    public void FailNextAppendOf(string stepName)
    {
        _failingStepName = stepName;
    }

    /// <summary>
    /// Fails the next completion of the started step with this name.
    /// </summary>
    public void FailNextCompletionOf(string stepName)
    {
        _failingCompletionName = stepName;
    }

    /// <summary>
    /// Fails the next update that sets a run to this status.
    /// </summary>
    public void FailNextUpdateTo(RunStatus status)
    {
        _failingRunStatus = status;
    }

    /// <summary>
    /// Fails the next renewal of a lease with this exception, for example the
    /// <see cref="TaskCanceledException"/> of a client that timed out; <see cref="FirstRenewal"/>
    /// then waits for the renewal after it.
    /// </summary>
    public void FailNextRenewalWith(Exception exception)
    {
        _renewalFailure = exception;
    }

    /// <summary>
    /// Fails the next claim of a resumer before it claims anything.
    /// </summary>
    public void FailNextClaim()
    {
        _failNextClaim = true;
    }

    /// <summary>
    /// Runs the action once the next claim of a resumer took its runs, before the resumer gets
    /// them, for example to stop the host at that moment.
    /// </summary>
    public void AfterNextClaim(Action action)
    {
        _afterNextClaim = action;
    }

    public Task<RunCreation> CreateRunAsync(WorkflowRun run, RunLease? lease = null, CancellationToken cancellationToken = default)
    {
        return inner.CreateRunAsync(run, lease, cancellationToken);
    }

    public Task<WorkflowRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        return inner.GetRunAsync(runId, cancellationToken);
    }

    public Task UpdateRunAsync(WorkflowRun run, long fencingToken, CancellationToken cancellationToken = default)
    {
        if (run.Status == _failingRunStatus)
        {
            _failingRunStatus = null;
            return Task.FromException(LostConnection());
        }

        return inner.UpdateRunAsync(run, fencingToken, cancellationToken);
    }

    public Task<IReadOnlyList<StepRecord>> GetStepsAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        return inner.GetStepsAsync(runId, cancellationToken);
    }

    public Task AppendStepAsync(StepRecord step, long fencingToken, CancellationToken cancellationToken = default)
    {
        if (step.Name == _failingStepName)
        {
            _failingStepName = null;
            return Task.FromException(LostConnection());
        }

        return inner.AppendStepAsync(step, fencingToken, cancellationToken);
    }

    public Task CompleteStepAsync(StepRecord step, long fencingToken, CancellationToken cancellationToken = default)
    {
        if (step.Name == _failingCompletionName)
        {
            _failingCompletionName = null;
            return Task.FromException(LostConnection());
        }

        return inner.CompleteStepAsync(step, fencingToken, cancellationToken);
    }

    public Task<RunLease?> TryClaimRunAsync(Guid runId, string owner, DateTimeOffset now, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        return inner.TryClaimRunAsync(runId, owner, now, duration, cancellationToken);
    }

    public async Task<IReadOnlyList<RunLease>> ClaimRunsAsync(string owner, DateTimeOffset now, TimeSpan duration, int maxCount, CancellationToken cancellationToken = default)
    {
        if (_failNextClaim)
        {
            _failNextClaim = false;
            throw LostConnection();
        }

        var leases = await inner.ClaimRunsAsync(owner, now, duration, maxCount, cancellationToken);
        if (leases.Count > 0 && Interlocked.Exchange(ref _afterNextClaim, null) is { } action)
        {
            // Off the caller's thread, so a host that starts the resumer has returned from its start.
            await Task.Yield();
            action();
        }

        return leases;
    }

    public async Task<RunLease?> RenewLeaseAsync(RunLease lease, DateTimeOffset now, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        if (_renewalFailure is { } failure)
        {
            _renewalFailure = null;
            throw failure;
        }

        var renewed = await inner.RenewLeaseAsync(lease, now, duration, cancellationToken);
        _renewalAttempted.TrySetResult(renewed);

        return renewed;
    }

    public Task ReleaseLeaseAsync(RunLease lease, CancellationToken cancellationToken = default)
    {
        return inner.ReleaseLeaseAsync(lease, cancellationToken);
    }

    private static IOException LostConnection()
    {
        return new IOException("The connection to the database was lost.");
    }
}
