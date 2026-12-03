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
    private string? _failingStepName;
    private string? _failingCompletionName;
    private RunStatus? _failingRunStatus;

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

    public Task CreateRunAsync(WorkflowRun run, CancellationToken cancellationToken = default)
    {
        return inner.CreateRunAsync(run, cancellationToken);
    }

    public Task<WorkflowRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        return inner.GetRunAsync(runId, cancellationToken);
    }

    public Task UpdateRunAsync(WorkflowRun run, CancellationToken cancellationToken = default)
    {
        if (run.Status == _failingRunStatus)
        {
            _failingRunStatus = null;
            return Task.FromException(LostConnection());
        }

        return inner.UpdateRunAsync(run, cancellationToken);
    }

    public Task<IReadOnlyList<StepRecord>> GetStepsAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        return inner.GetStepsAsync(runId, cancellationToken);
    }

    public Task AppendStepAsync(StepRecord step, CancellationToken cancellationToken = default)
    {
        if (step.Name == _failingStepName)
        {
            _failingStepName = null;
            return Task.FromException(LostConnection());
        }

        return inner.AppendStepAsync(step, cancellationToken);
    }

    public Task CompleteStepAsync(StepRecord step, CancellationToken cancellationToken = default)
    {
        if (step.Name == _failingCompletionName)
        {
            _failingCompletionName = null;
            return Task.FromException(LostConnection());
        }

        return inner.CompleteStepAsync(step, cancellationToken);
    }

    private static IOException LostConnection()
    {
        return new IOException("The connection to the database was lost.");
    }
}
