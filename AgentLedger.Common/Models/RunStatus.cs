namespace AgentLedger.Common.Models;

/// <summary>
/// The state of a workflow run in the journal.
/// </summary>
public enum RunStatus
{
    /// <summary>
    /// The run has not finished. A run that stopped with its host stays in this state, so the next
    /// resume continues after its last recorded step.
    /// </summary>
    Running,

    /// <summary>
    /// The workflow returned; its output is stored on the run.
    /// </summary>
    Completed,

    /// <summary>
    /// The workflow or one of its steps threw; the error is stored on the run.
    /// </summary>
    Failed
}
