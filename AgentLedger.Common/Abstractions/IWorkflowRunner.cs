using AgentLedger.Common.Models;

namespace AgentLedger.Common.Abstractions;

/// <summary>
/// Starts, resumes and reads workflow runs.
/// </summary>
/// <remarks>
/// A run is executed by one caller at a time: two callers that execute one run at once would both
/// run its next step. The runner executes a run only under a lease on it, which it renews while the
/// run executes, so it refuses a run that another caller or another host executes with
/// <c>AGLC0302-01</c>, and stops with <c>AGLS0301-01</c> when another host took its lease over.
/// </remarks>
public interface IWorkflowRunner
{
    /// <summary>
    /// Stores a run of a workflow without executing it, so a resumer or a later call of
    /// <see cref="ResumeAsync"/> executes it.
    /// </summary>
    /// <remarks>
    /// - The id comes back as soon as the run is stored, so a caller that needs the id, for example
    ///   to answer an HTTP request, has it even when the execution fails later.
    /// - The catalog must know the workflow under its name, as the same class; otherwise
    ///   <c>AGLC0101-01</c> is thrown before anything is stored.
    /// </remarks>
    /// <returns>The id of the run.</returns>
    Task<Guid> EnqueueAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a run of a workflow and executes it until it completes, fails or its host stops.
    /// </summary>
    /// <remarks>
    /// - The workflow runs inline: the call returns once the run completes, fails or its host
    ///   stops, and only then with the id of the run.
    /// - The catalog must know the workflow under its name, as the same class; otherwise
    ///   <c>AGLC0101-01</c> is thrown before anything is stored, because the run could never be
    ///   resumed.
    /// - A workflow that fails is a normal outcome: the run is stored as failed and its id is
    ///   returned.
    /// - When <paramref name="cancellationToken"/> stops the run, the run stays running and an
    ///   <see cref="OperationCanceledException"/> is passed on; <see cref="ResumeAsync"/> continues
    ///   it later. Nothing is marked failed while the host stops: no new step starts, and a step
    ///   that throws meanwhile is not recorded.
    /// - A store that fails to write leaves the run running as well, and
    ///   <see cref="Exceptions.AgentLedgerException"/> <c>AGLS0201-01</c> is passed on.
    /// </remarks>
    /// <returns>The id of the run.</returns>
    Task<Guid> StartAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input, CancellationToken cancellationToken = default);

    /// <summary>
    /// Continues a run after its last recorded step. A run that already completed or failed is
    /// returned as it is.
    /// </summary>
    /// <returns>The run as it is after the resume.</returns>
    Task<WorkflowRun> ResumeAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns a run, or <c>null</c> when no run has the id.
    /// </summary>
    Task<WorkflowRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records the decision of a person about an approval a run waits for, and sets the run running
    /// again.
    /// </summary>
    /// <remarks>
    /// - The run goes on with the next resume: a resumer picks it up, or a call of
    ///   <see cref="ResumeAsync"/> continues it.
    /// - Who may decide is the host's to check before the call; the decision records who did.
    /// - A decision after the deadline is not recorded: while the run still waits, it ends with the
    ///   status <c>Expired</c> and <c>AGLC0303-03</c> is thrown; once a resumer expired it,
    ///   <c>AGLC0303-01</c> is thrown, and <c>AGLC0302-01</c> while a resumer holds it.
    /// </remarks>
    /// <exception cref="Exceptions.AgentLedgerException">
    /// <c>AGLC0301-01</c> when the run does not exist; <c>AGLC0303-01</c> when it does not wait;
    /// <c>AGLC0303-02</c> when no step waits under <paramref name="stepName"/>;
    /// <c>AGLC0303-03</c> when the approval expired; <c>AGLC0302-01</c> when another caller holds
    /// the run.
    /// </exception>
    /// <returns>The run as it is after the decision.</returns>
    Task<WorkflowRun> DecideAsync(Guid runId, string stepName, ApprovalDecision decision, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records what a person found out about a call whose outcome stayed unknown, and sets the run
    /// running again.
    /// </summary>
    /// <remarks>
    /// - <see cref="OutcomeSettlement{TOutput}.TookEffect"/> completes the step with the output, so
    ///   the resumed workflow goes on as if the call had answered; the tool is not called again.
    /// - <see cref="OutcomeSettlement{TOutput}.DidNotTakeEffect"/> fails the step, so the resumed
    ///   workflow gets <see cref="Exceptions.StepFailedException"/> and decides what follows.
    /// - The run goes on with the next resume, as after a decision.
    /// - <typeparamref name="TOutput"/> must be the output type of the tool, so the workflow reads
    ///   the output back as the tool would have returned it.
    /// </remarks>
    /// <exception cref="Exceptions.AgentLedgerException">
    /// <c>AGLC0301-01</c> when the run does not exist; <c>AGLC0304-01</c> when the run or the step
    /// named <paramref name="stepName"/> has no unknown outcome; <c>AGLC0304-02</c> when the output
    /// of a <see cref="OutcomeSettlement{TOutput}.TookEffect"/> is not of the output type of the
    /// tool; <c>AGLC0302-01</c> when another caller holds the run.
    /// </exception>
    /// <returns>The run as it is after the settlement.</returns>
    Task<WorkflowRun> SettleOutcomeAsync<TOutput>(Guid runId, string stepName, OutcomeSettlement<TOutput> settlement, CancellationToken cancellationToken = default);
}
