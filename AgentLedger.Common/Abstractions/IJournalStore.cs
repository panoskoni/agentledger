using AgentLedger.Common.Models;

namespace AgentLedger.Common.Abstractions;

/// <summary>
/// Stores runs, their steps and the leases on them.
/// </summary>
/// <remarks>
/// - A step changes at most once after it is appended: a started step gets its outcome, and a
///   waiting step its decision or its expiry. Apart from that, only the run changes state.
/// - Every write to a run carries the fencing token of the lease it is made under, and fails with
///   <c>AGLS0301-01</c> when the run was claimed again since; a run that was never claimed has the
///   token 0.
/// - When a write throws anything other than <see cref="Exceptions.AgentLedgerException"/>, the
///   runner passes it on as <c>AGLS0201-01</c> and the run stays running, so a store that fails for
///   a moment never fails a run.
/// </remarks>
public interface IJournalStore
{
    /// <summary>
    /// Stores a new run, with the lease of the host that starts it, if any, unless a run with the
    /// same id exists.
    /// </summary>
    /// <remarks>
    /// - The check of the id and the write must be one atomic operation, so of two callers that
    ///   create the same run at the same moment exactly one gets <see cref="RunCreation.Created"/>.
    /// - An existing run is a normal outcome and changes nothing: neither the run nor its lease.
    /// - A run created without a lease has the fencing token 0, and one created with a lease has the
    ///   token of that lease, which the runner sets to 1; the runner reads a token above 1, a run
    ///   that was claimed before, as a resume in its telemetry.
    /// </remarks>
    /// <param name="run">The run.</param>
    /// <param name="lease">The lease the run is created with; <c>null</c> for a run that a resumer claims later.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>Whether the run was stored or existed already.</returns>
    Task<RunCreation> CreateRunAsync(WorkflowRun run, RunLease? lease = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns a run, or <c>null</c> when no run has the id.
    /// </summary>
    Task<WorkflowRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the stored state of a run; its lease stays as it is.
    /// </summary>
    /// <exception cref="Exceptions.AgentLedgerException">
    /// <c>AGLC0301-01</c> when the run does not exist; <c>AGLS0301-01</c> when the fencing token is
    /// not the current one.
    /// </exception>
    Task UpdateRunAsync(WorkflowRun run, long fencingToken, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the steps of a run, ordered by <see cref="StepRecord.Sequence"/>.
    /// </summary>
    Task<IReadOnlyList<StepRecord>> GetStepsAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Appends a step at <see cref="StepRecord.Sequence"/>.
    /// </summary>
    /// <remarks>
    /// The checks of the fencing token and the position and the write must be one atomic
    /// operation, so two writers can never both record a step at the same position.
    /// </remarks>
    /// <exception cref="Exceptions.AgentLedgerException">
    /// <c>AGLS0101-01</c> when a step already exists at the position; <c>AGLS0101-02</c> when the
    /// position before it has no step; <c>AGLS0301-01</c> when the fencing token is not the current
    /// one; <c>AGLC0301-01</c> when the run does not exist.
    /// </exception>
    Task AppendStepAsync(StepRecord step, long fencingToken, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces a started, waiting or unknown step with its outcome, at <see cref="StepRecord.Sequence"/>.
    /// </summary>
    /// <remarks>
    /// - A call to a tool that is not safe to retry is appended as <see cref="StepStatus.Started"/>
    ///   before the call, and its outcome replaces that record once the call ends.
    /// - An approval is appended as <see cref="StepStatus.Waiting"/>, and its decision or its expiry
    ///   replaces that record.
    /// - A step with an unknown outcome is replaced once, when a person settles it.
    /// - The checks of the fencing token and of an open step with the same name at the position and
    ///   the write must be one atomic operation, so two writers can never both record the outcome
    ///   of one step.
    /// </remarks>
    /// <exception cref="Exceptions.AgentLedgerException">
    /// <c>AGLS0101-03</c> when the position holds no started, waiting or unknown step with the name of
    /// <paramref name="step"/>; <c>AGLS0301-01</c> when the fencing token is not the current one;
    /// <c>AGLC0301-01</c> when the run does not exist.
    /// </exception>
    Task CompleteStepAsync(StepRecord step, long fencingToken, CancellationToken cancellationToken = default);

    /// <summary>
    /// Claims a run for <paramref name="owner"/>, unless another lease on it is still live at
    /// <paramref name="now"/>.
    /// </summary>
    /// <remarks>
    /// The check and the claim must be one atomic operation, and every claim raises the fencing
    /// token of the run by one.
    /// </remarks>
    /// <returns>The new lease, or <c>null</c> when the run has a live lease or does not exist.</returns>
    Task<RunLease?> TryClaimRunAsync(Guid runId, string owner, DateTimeOffset now, TimeSpan duration, CancellationToken cancellationToken = default);

    /// <summary>
    /// Claims up to <paramref name="maxCount"/> runs that need a host and have no live lease at
    /// <paramref name="now"/>, least recently updated first, for a resumer: running runs, and waiting runs whose
    /// deadline passed, which the resumer ends as expired.
    /// </summary>
    /// <remarks>
    /// - Two resumers that claim at the same time must never get the same run; the PostgreSQL store
    ///   skips the rows another transaction has locked.
    /// - The claim sets <see cref="WorkflowRun.UpdatedAt"/> to <paramref name="now"/>, so a run that
    ///   fails on every resume goes to the back of the queue instead of taking every claim.
    /// </remarks>
    Task<IReadOnlyList<RunLease>> ClaimRunsAsync(string owner, DateTimeOffset now, TimeSpan duration, int maxCount, CancellationToken cancellationToken = default);

    /// <summary>
    /// Extends a lease, as long as it is still the current lease of the run.
    /// </summary>
    /// <returns>The extended lease, or <c>null</c> when another host claimed the run since.</returns>
    Task<RunLease?> RenewLeaseAsync(RunLease lease, DateTimeOffset now, TimeSpan duration, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends a lease, so the run can be claimed at once, as long as it is still the current lease of
    /// the run; otherwise nothing happens.
    /// </summary>
    Task ReleaseLeaseAsync(RunLease lease, CancellationToken cancellationToken = default);
}
