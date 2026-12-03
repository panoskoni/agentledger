namespace AgentLedger.Common.Models;

/// <summary>
/// The state of a step in the journal.
/// </summary>
/// <remarks>
/// A store may save the number, so every value is fixed and a value is never renumbered.
/// </remarks>
public enum StepStatus
{
    /// <summary>
    /// The step's call started and has no result yet. Written only before a call to a tool that is
    /// not safe to retry, so a resumed run can tell an interrupted call from one that never started.
    /// </summary>
    Started = 0,

    /// <summary>
    /// The step finished; its result is stored on the step.
    /// </summary>
    Completed = 1,

    /// <summary>
    /// The step threw; the error is stored on the step.
    /// </summary>
    Failed = 2
}
