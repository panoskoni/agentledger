namespace AgentLedger.Common.Models;

/// <summary>
/// The state of a workflow run in the journal.
/// </summary>
/// <remarks>
/// A store may save the number, so every value is fixed and a value is never renumbered.
/// </remarks>
public enum RunStatus
{
    /// <summary>
    /// The run has not finished. A run that stopped with its host stays in this state, so the next
    /// resume continues after its last recorded step.
    /// </summary>
    Running = 0,

    /// <summary>
    /// The workflow returned; its output is stored on the run.
    /// </summary>
    Completed = 1,

    /// <summary>
    /// The workflow or one of its steps threw; the error is stored on the run.
    /// </summary>
    Failed = 2,

    /// <summary>
    /// A call to a tool that is not safe to retry ended without an answer, and no check could tell
    /// whether it took effect. The run stops instead of calling the tool again, and the error of the
    /// step is stored on the run; a person settles the outcome.
    /// </summary>
    /// <remarks>
    /// No API settles such a run yet; until one does, a resume returns the run as it is.
    /// </remarks>
    OutcomeUnknown = 3
}
