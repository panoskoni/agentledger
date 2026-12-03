using AgentLedger.Common.Models;

namespace AgentLedger.Common.Abstractions;

/// <summary>
/// Stores runs and their steps.
/// </summary>
/// <remarks>
/// - A step changes at most once after it is appended: a started step gets its outcome. Apart from
///   that, only the run changes state.
/// - When a write throws anything other than <see cref="Exceptions.AgentLedgerException"/>, the
///   runner passes it on as <c>AGLS0201-01</c> and the run stays running, so a store that fails for
///   a moment never fails a run.
/// </remarks>
public interface IJournalStore
{
    /// <summary>
    /// Stores a new run.
    /// </summary>
    Task CreateRunAsync(WorkflowRun run, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns a run, or <c>null</c> when no run has the id.
    /// </summary>
    Task<WorkflowRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the stored state of a run.
    /// </summary>
    /// <exception cref="Exceptions.AgentLedgerException"><c>AGLC0301-01</c> when the run does not exist.</exception>
    Task UpdateRunAsync(WorkflowRun run, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the steps of a run, ordered by <see cref="StepRecord.Sequence"/>.
    /// </summary>
    Task<IReadOnlyList<StepRecord>> GetStepsAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Appends a step at <see cref="StepRecord.Sequence"/>.
    /// </summary>
    /// <remarks>
    /// The check that the position is free and the write must be one atomic operation, so two
    /// writers can never both record a step at the same position.
    /// </remarks>
    /// <exception cref="Exceptions.AgentLedgerException">
    /// <c>AGLS0101-01</c> when a step already exists at the position; <c>AGLS0101-02</c> when the
    /// position before it has no step; <c>AGLC0301-01</c> when the run does not exist.
    /// </exception>
    Task AppendStepAsync(StepRecord step, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces a started step with its outcome, at <see cref="StepRecord.Sequence"/>.
    /// </summary>
    /// <remarks>
    /// A call to a tool that is not safe to retry is appended as <see cref="StepStatus.Started"/>
    /// before the call, and its outcome replaces that record once the call ends. The check that the
    /// position holds a started step with the same name and the write must be one atomic operation,
    /// so two writers can never both record the outcome of one call.
    /// </remarks>
    /// <exception cref="Exceptions.AgentLedgerException">
    /// <c>AGLS0101-03</c> when the position holds no started step with the name of
    /// <paramref name="step"/>; <c>AGLC0301-01</c> when the run does not exist.
    /// </exception>
    Task CompleteStepAsync(StepRecord step, CancellationToken cancellationToken = default);
}
