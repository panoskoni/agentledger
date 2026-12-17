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
    /// - The input must survive JSON: one that cannot be read back, or that loses a value on the way,
    ///   such as a value tuple, is refused with <c>AGLC0202-01</c> before anything is stored.
    /// </remarks>
    /// <returns>The id of the run.</returns>
    Task<Guid> EnqueueAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores a run under an id the caller chose, unless that run is stored already, so a caller that
    /// did not get the answer can send the same request again.
    /// </summary>
    /// <remarks>
    /// - The same id with the same workflow and input returns the id and changes nothing, whatever
    ///   became of the run meanwhile. Inputs are compared as JSON, by value and not by the order of
    ///   the properties.
    /// - The id is unique in the whole store, across workflows, for as long as the run is stored.
    ///   Every tool call of the run sends it to its target as a part of the idempotency key, so an id
    ///   must never be used again for other work, not even in another database.
    /// - A caller that answers untrusted clients must not take the id from them without a check of who
    ///   owns it, because <c>AGLC0305-01</c> tells that a run exists.
    /// </remarks>
    /// <param name="workflow">The workflow.</param>
    /// <param name="input">The input of the run.</param>
    /// <param name="runId">The id of the run, such as <c>Guid.CreateVersion7()</c>, kept by the caller before the call.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <exception cref="ArgumentException"><paramref name="runId"/> is empty.</exception>
    /// <exception cref="Exceptions.AgentLedgerException"><c>AGLC0305-01</c> when the id belongs to a run of another workflow or with another input.</exception>
    /// <returns>The id of the run.</returns>
    Task<Guid> EnqueueAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input, Guid runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a run of a workflow and executes it until it completes, fails or its host stops.
    /// </summary>
    /// <remarks>
    /// - The workflow runs inline: the call returns once the run completes, fails or its host
    ///   stops, and only then with the id of the run.
    /// - The catalog must know the workflow under its name, as the same class; otherwise
    ///   <c>AGLC0101-01</c> is thrown before anything is stored, because the run could never be
    ///   resumed. An input that cannot be read back from JSON, or that loses a value on the way, such
    ///   as a value tuple, is refused with <c>AGLC0202-01</c> as early, and the workflow gets the input
    ///   as it was read back.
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
    /// Starts a run under an id the caller chose and executes it, or goes on with the run that has
    /// the id already.
    /// </summary>
    /// <remarks>
    /// - The same id with the same workflow and input never starts a second run. A run that is free,
    ///   because it was only enqueued or its host crashed, is executed after its last recorded step, as
    ///   by <see cref="ResumeAsync"/>.
    /// - A run that ended, waits or has an unknown outcome is left as it is; a failed one is not
    ///   executed again, so a new attempt needs a new id.
    /// - A run that another caller or another host executes is left to it, and the id is returned
    ///   without waiting. The id alone therefore does not say that the run ended: read its state with
    ///   <see cref="GetRunAsync"/>. A run that is still running and that nobody executes any more goes
    ///   on with a resumer or the next call.
    /// - The rules for the id are those of
    ///   <see cref="EnqueueAsync{TInput, TOutput}(IWorkflow{TInput, TOutput}, TInput, Guid, CancellationToken)"/>.
    /// </remarks>
    /// <param name="workflow">The workflow.</param>
    /// <param name="input">The input of the run.</param>
    /// <param name="runId">The id of the run, such as <c>Guid.CreateVersion7()</c>, kept by the caller before the call.</param>
    /// <param name="cancellationToken">Stops the execution; the run stays running.</param>
    /// <exception cref="ArgumentException"><paramref name="runId"/> is empty.</exception>
    /// <exception cref="Exceptions.AgentLedgerException"><c>AGLC0305-01</c> when the id belongs to a run of another workflow or with another input.</exception>
    /// <returns>The id of the run.</returns>
    Task<Guid> StartAsync<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow, TInput input, Guid runId, CancellationToken cancellationToken = default);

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
    /// tool, and <c>AGLC0202-01</c> when it cannot be read back from JSON or loses a value on the way,
    /// and then the outcome stays unknown; <c>AGLC0302-01</c> when another caller holds the run.
    /// </exception>
    /// <returns>The run as it is after the settlement.</returns>
    Task<WorkflowRun> SettleOutcomeAsync<TOutput>(Guid runId, string stepName, OutcomeSettlement<TOutput> settlement, CancellationToken cancellationToken = default);
}
