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
/// </remarks>
public sealed class InMemoryJournalStore : IJournalStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, RunEntry> _runs = [];

    public Task CreateRunAsync(WorkflowRun run, RunLease? lease = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        lock (_lock)
        {
            var entry = new RunEntry(run)
            {
                LeaseOwner = lease?.Owner,
                LeaseExpiresAt = lease?.ExpiresAt,
                FencingToken = lease?.FencingToken ?? 0
            };

            if (!_runs.TryAdd(run.RunId, entry))
            {
                throw new InvalidOperationException($"A run with the id {run.RunId} already exists.");
            }
        }

        return Task.CompletedTask;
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

    public Task<RunLease?> TryClaimRunAsync(Guid runId, string owner, DateTimeOffset now, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);

        lock (_lock)
        {
            var lease = _runs.TryGetValue(runId, out var entry) && !entry.HasLiveLease(now)
                ? entry.Claim(owner, now + duration)
                : null;

            return Task.FromResult(lease);
        }
    }

    public Task<IReadOnlyList<RunLease>> ClaimRunsAsync(string owner, DateTimeOffset now, TimeSpan duration, int maxCount, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);

        lock (_lock)
        {
            IReadOnlyList<RunLease> leases =
            [
                .. _runs.Values
                    .Where(entry => entry.NeedsWork(now) && !entry.HasLiveLease(now))
                    .OrderBy(entry => entry.Run.UpdatedAt)
                    .Take(maxCount)
                    .Select(entry => entry.ClaimForResumer(owner, now, now + duration))
            ];

            return Task.FromResult(leases);
        }
    }

    public Task<RunLease?> RenewLeaseAsync(RunLease lease, DateTimeOffset now, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);

        lock (_lock)
        {
            if (!_runs.TryGetValue(lease.RunId, out var entry) || !entry.IsHeldBy(lease))
            {
                return Task.FromResult<RunLease?>(null);
            }

            entry.LeaseExpiresAt = now + duration;

            return Task.FromResult<RunLease?>(lease with { ExpiresAt = now + duration });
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

        public RunLease Claim(string owner, DateTimeOffset expiresAt)
        {
            FencingToken++;
            LeaseOwner = owner;
            LeaseExpiresAt = expiresAt;

            return new RunLease { RunId = Run.RunId, Owner = owner, FencingToken = FencingToken, ExpiresAt = expiresAt };
        }

        // A resumer's claim also moves the run to the back of the queue, so a run that fails on
        // every resume does not take every claim.
        public RunLease ClaimForResumer(string owner, DateTimeOffset now, DateTimeOffset expiresAt)
        {
            Run = Run with { UpdatedAt = now };

            return Claim(owner, expiresAt);
        }
    }
}
