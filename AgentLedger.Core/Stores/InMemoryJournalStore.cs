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
/// </remarks>
public sealed class InMemoryJournalStore : IJournalStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, WorkflowRun> _runs = [];
    private readonly Dictionary<Guid, List<StepRecord>> _steps = [];

    public Task CreateRunAsync(WorkflowRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        lock (_lock)
        {
            if (!_runs.TryAdd(run.RunId, run))
            {
                throw new InvalidOperationException($"A run with the id {run.RunId} already exists.");
            }

            _steps[run.RunId] = [];
        }

        return Task.CompletedTask;
    }

    public Task<WorkflowRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            return Task.FromResult(_runs.GetValueOrDefault(runId));
        }
    }

    public Task UpdateRunAsync(WorkflowRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        lock (_lock)
        {
            if (!_runs.ContainsKey(run.RunId))
            {
                throw RunNotFound(run.RunId);
            }

            _runs[run.RunId] = run;
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<StepRecord>> GetStepsAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            IReadOnlyList<StepRecord> steps = _steps.TryGetValue(runId, out var recorded) ? [.. recorded] : [];

            return Task.FromResult(steps);
        }
    }

    public Task AppendStepAsync(StepRecord step, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(step);

        lock (_lock)
        {
            if (!_steps.TryGetValue(step.RunId, out var steps))
            {
                throw RunNotFound(step.RunId);
            }

            // The position check and the append happen under the same lock, so two writers can
            // never both record a step at one position.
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

    public Task CompleteStepAsync(StepRecord step, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(step);

        lock (_lock)
        {
            if (!_steps.TryGetValue(step.RunId, out var steps))
            {
                throw RunNotFound(step.RunId);
            }

            // The check and the replacement happen under the same lock, so two writers can never
            // both record the outcome of one call.
            if (step.Sequence < 0
                || step.Sequence >= steps.Count
                || steps[step.Sequence] is not { Status: StepStatus.Started } started
                || !string.Equals(started.Name, step.Name, StringComparison.Ordinal))
            {
                throw new AgentLedgerException(
                    ErrorCodes.StepNotStarted,
                    $"Run {step.RunId} has no started step '{step.Name}' at position {step.Sequence}; another writer recorded its outcome first.");
            }

            steps[step.Sequence] = step;
        }

        return Task.CompletedTask;
    }

    private static AgentLedgerException RunNotFound(Guid runId)
    {
        return new AgentLedgerException(ErrorCodes.RunNotFound, $"No run exists with the id {runId}.");
    }
}
