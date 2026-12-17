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
    private bool _renewalsHang;
    private bool _renewalsFail;
    private string? _appendToFollow;
    private Action? _afterAppend;
    private Action? _beforeNextCreation;
    private Action? _afterNextCreation;
    private Action? _afterNextClaim;
    private bool _failNextClaim;
    private Action? _afterNextRenewal;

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
    /// Runs the action once the next renewal of a lease is stored, before its caller hears of it, for
    /// example to let the time pass that the store took to answer.
    /// </summary>
    public void AfterNextRenewal(Action action)
    {
        _afterNextRenewal = action;
    }

    /// <summary>
    /// Every renewal from now on never answers and ignores its token, as on a connection that hangs.
    /// </summary>
    public void HangRenewals()
    {
        _renewalsHang = true;
    }

    /// <summary>
    /// Every renewal from now on fails, as while the database is down.
    /// </summary>
    public void FailRenewals()
    {
        _renewalsFail = true;
    }

    /// <summary>
    /// Runs the action right before the next run is stored, for example to let another host create
    /// the run first; an action that throws fails the creation and nothing is stored.
    /// </summary>
    public void BeforeNextCreation(Action action)
    {
        _beforeNextCreation = action;
    }

    /// <summary>
    /// Runs the action once the next run is stored, before its caller hears of it, for example to let
    /// the time pass that the store took to answer; an action that throws loses the answer.
    /// </summary>
    public void AfterNextCreation(Action action)
    {
        _afterNextCreation = action;
    }

    /// <summary>
    /// Runs the action once the next append of the step with this name is stored, before its caller
    /// hears of it.
    /// </summary>
    public void AfterNextAppendOf(string stepName, Action action)
    {
        _appendToFollow = stepName;
        _afterAppend = action;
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

    public async Task<RunCreation> CreateRunAsync(WorkflowRun run, LeaseRequest? lease = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Exchange(ref _beforeNextCreation, null)?.Invoke();
        var creation = await inner.CreateRunAsync(run, lease, cancellationToken);
        Interlocked.Exchange(ref _afterNextCreation, null)?.Invoke();

        return creation;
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

        if (step.Name == _appendToFollow)
        {
            _appendToFollow = null;
            return RunAfterAsync(inner.AppendStepAsync(step, fencingToken, cancellationToken), _afterAppend);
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

    public Task<RunLease?> TryClaimRunAsync(Guid runId, LeaseRequest request, CancellationToken cancellationToken = default)
    {
        return inner.TryClaimRunAsync(runId, request, cancellationToken);
    }

    public async Task<IReadOnlyList<RunLease>> ClaimRunsAsync(LeaseRequest request, DateTimeOffset now, int maxCount, CancellationToken cancellationToken = default)
    {
        if (_failNextClaim)
        {
            _failNextClaim = false;
            throw LostConnection();
        }

        var leases = await inner.ClaimRunsAsync(request, now, maxCount, cancellationToken);
        if (leases.Count > 0 && Interlocked.Exchange(ref _afterNextClaim, null) is { } action)
        {
            // Off the caller's thread, so a host that starts the resumer has returned from its start.
            await Task.Yield();
            action();
        }

        return leases;
    }

    public async Task<RunLease?> RenewLeaseAsync(RunLease lease, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        if (_renewalsHang)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, CancellationToken.None);
        }

        if (_renewalsFail)
        {
            throw LostConnection();
        }

        if (_renewalFailure is { } failure)
        {
            _renewalFailure = null;
            throw failure;
        }

        var renewed = await inner.RenewLeaseAsync(lease, duration, cancellationToken);
        Interlocked.Exchange(ref _afterNextRenewal, null)?.Invoke();
        _renewalAttempted.TrySetResult(renewed);

        return renewed;
    }

    public Task ReleaseLeaseAsync(RunLease lease, CancellationToken cancellationToken = default)
    {
        return inner.ReleaseLeaseAsync(lease, cancellationToken);
    }

    private static async Task RunAfterAsync(Task call, Action? action)
    {
        await call;
        action?.Invoke();
    }

    private static IOException LostConnection()
    {
        return new IOException("The connection to the database was lost.");
    }
}
