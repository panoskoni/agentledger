using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;

namespace AgentLedger.Core.Stores;

/// <summary>
/// Keeps the journal in memory, for tests and local use.
/// </summary>
/// <remarks>
/// - Everything is lost when the process ends, so this store cannot resume a run after a crash;
///   use the PostgreSQL store for that.
/// - Runs and steps are immutable records, so the store hands them out without copying them;
///   the step lists it returns are copies.
/// - Every operation runs under one lock, which makes each check and its write atomic.
/// - The clock the store is created with judges the leases, so a test that passes the same fake
///   clock to the store and to the runner expires both at once.
/// </remarks>
/// <param name="timeProvider">The clock of the leases.</param>
public sealed class InMemoryJournalStore(TimeProvider timeProvider) : IJournalStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, RunEntry> _runs = [];

    /// <summary>
    /// Creates a store that judges its leases by the clock of the system.
    /// </summary>
    public InMemoryJournalStore()
        : this(TimeProvider.System)
    {
    }

    public Task<RunCreation> CreateRunAsync(WorkflowRun run, LeaseRequest? lease = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        ValidateRequest(lease);

        lock (_lock)
        {
            var entry = new RunEntry(run);
            if (!_runs.TryAdd(run.RunId, entry))
            {
                return Task.FromResult<RunCreation>(new RunCreation.AlreadyExists());
            }

            return Task.FromResult<RunCreation>(new RunCreation.Created(lease is null ? null : entry.Claim(lease, timeProvider.GetUtcNow())));
        }
    }

    public Task<WorkflowRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            return Task.FromResult(_runs.GetValueOrDefault(runId)?.Run);
        }
    }

    public Task UpdateRunAsync(WorkflowRun run, long fencingToken, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        lock (_lock)
        {
            GetForWrite(run.RunId, fencingToken).Run = run;
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<StepRecord>> GetStepsAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            IReadOnlyList<StepRecord> steps = _runs.TryGetValue(runId, out var entry) ? [.. entry.Steps] : [];

            return Task.FromResult(steps);
        }
    }

    public Task AppendStepAsync(StepRecord step, long fencingToken, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(step);

        lock (_lock)
        {
            var steps = GetForWrite(step.RunId, fencingToken).Steps;

            if (step.Sequence < steps.Count)
            {
                throw new AgentLedgerException(
                    ErrorCodes.StepPositionTaken,
                    $"Run {step.RunId} already has step '{steps[step.Sequence].Name}' at position {step.Sequence}; another writer recorded it first.");
            }

            if (step.Sequence > steps.Count)
            {
                throw new AgentLedgerException(
                    ErrorCodes.StepOutOfOrder,
                    $"Run {step.RunId} has {steps.Count} steps, so the next step goes to position {steps.Count}, not {step.Sequence}.");
            }

            steps.Add(step);
        }

        return Task.CompletedTask;
    }

    public Task CompleteStepAsync(StepRecord step, long fencingToken, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(step);

        lock (_lock)
        {
            var steps = GetForWrite(step.RunId, fencingToken).Steps;

            if (step.Sequence < 0
                || step.Sequence >= steps.Count
                || steps[step.Sequence] is not { Status: StepStatus.Started or StepStatus.Waiting or StepStatus.OutcomeUnknown } open
                || !string.Equals(open.Name, step.Name, StringComparison.Ordinal))
            {
                throw new AgentLedgerException(
                    ErrorCodes.StepNotStarted,
                    $"Run {step.RunId} has no started, waiting or unknown step '{step.Name}' at position {step.Sequence}; another writer recorded its outcome first.");
            }

            steps[step.Sequence] = step;
        }

        return Task.CompletedTask;
    }

    public Task<RunLease?> TryClaimRunAsync(Guid runId, LeaseRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        lock (_lock)
        {
            var leaseNow = timeProvider.GetUtcNow();
            var lease = _runs.TryGetValue(runId, out var entry) && !entry.HasLiveLease(leaseNow)
                ? entry.Claim(request, leaseNow)
                : null;

            return Task.FromResult(lease);
        }
    }

    public Task<IReadOnlyList<RunLease>> ClaimRunsAsync(LeaseRequest request, DateTimeOffset now, int maxCount, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        lock (_lock)
        {
            var leaseNow = timeProvider.GetUtcNow();
            IReadOnlyList<RunLease> leases =
            [
                .. _runs.Values
                    .Where(entry => entry.NeedsWork(now) && !entry.HasLiveLease(leaseNow))
                    .OrderBy(entry => entry.Run.UpdatedAt)
                    .Take(maxCount)
                    .Select(entry => entry.ClaimForResumer(request, leaseNow, now))
            ];

            return Task.FromResult(leases);
        }
    }

    public Task<RunLease?> RenewLeaseAsync(RunLease lease, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);

        lock (_lock)
        {
            var leaseNow = timeProvider.GetUtcNow();
            if (!_runs.TryGetValue(lease.RunId, out var entry) || !entry.IsHeldBy(lease) || !entry.HasLiveLease(leaseNow))
            {
                return Task.FromResult<RunLease?>(null);
            }

            var expiresAt = leaseNow + duration;
            entry.LeaseExpiresAt = expiresAt;

            return Task.FromResult<RunLease?>(lease with { ExpiresAt = expiresAt });
        }
    }

    public Task ReleaseLeaseAsync(RunLease lease, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);

        lock (_lock)
        {
            if (_runs.TryGetValue(lease.RunId, out var entry) && entry.IsHeldBy(lease))
            {
                entry.LeaseOwner = null;
                entry.LeaseExpiresAt = null;
            }
        }

        return Task.CompletedTask;
    }

    private static void ValidateRequest(LeaseRequest? request)
    {
        if (request is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(request.Owner);
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(request.Duration, TimeSpan.Zero);
        }
    }

    private static AgentLedgerException RunNotFound(Guid runId)
    {
        return new AgentLedgerException(ErrorCodes.RunNotFound, $"No run exists with the id {runId}.");
    }

    private RunEntry GetForWrite(Guid runId, long fencingToken)
    {
        if (!_runs.TryGetValue(runId, out var entry))
        {
            throw RunNotFound(runId);
        }

        if (entry.FencingToken != fencingToken)
        {
            throw new AgentLedgerException(
                ErrorCodes.LeaseLost,
                $"Run {runId} is held under fencing token {entry.FencingToken}, not {fencingToken}; another host took over its lease.");
        }

        return entry;
    }

    // A run with its steps and the lease on it.
    private sealed class RunEntry(WorkflowRun run)
    {
        public WorkflowRun Run { get; set; } = run;

        public List<StepRecord> Steps { get; } = [];

        public string? LeaseOwner { get; set; }

        public DateTimeOffset? LeaseExpiresAt { get; set; }

        public long FencingToken { get; set; }

        public bool HasLiveLease(DateTimeOffset now)
        {
            return LeaseOwner is not null && LeaseExpiresAt > now;
        }

        // A running run goes on, and a waiting run whose deadline passed has to be ended.
        public bool NeedsWork(DateTimeOffset now)
        {
            return Run.Status is RunStatus.Running || (Run.Status is RunStatus.Waiting && Run.WaitUntil <= now);
        }

        public bool IsHeldBy(RunLease lease)
        {
            return FencingToken == lease.FencingToken && string.Equals(LeaseOwner, lease.Owner, StringComparison.Ordinal);
        }

        public RunLease Claim(LeaseRequest request, DateTimeOffset leaseNow)
        {
            var expiresAt = leaseNow + request.Duration;
            FencingToken++;
            LeaseOwner = request.Owner;
            LeaseExpiresAt = expiresAt;

            return new RunLease { RunId = Run.RunId, Owner = request.Owner, FencingToken = FencingToken, ExpiresAt = expiresAt };
        }

        // A resumer's claim also moves the run to the back of the queue, so a run that fails on
        // every resume does not take every claim.
        public RunLease ClaimForResumer(LeaseRequest request, DateTimeOffset leaseNow, DateTimeOffset updatedAt)
        {
            Run = Run with { UpdatedAt = updatedAt };

            return Claim(request, leaseNow);
        }
    }
}
