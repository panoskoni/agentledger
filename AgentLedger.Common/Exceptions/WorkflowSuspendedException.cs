namespace AgentLedger.Common.Exceptions;

/// <summary>
/// Thrown when a run has to wait for a person, so the workflow stops until the decision arrives.
/// </summary>
/// <remarks>
/// - The runner stores the run with the status <c>Waiting</c> and releases its lease; a decision
///   sets the run running again, and the resumed workflow gets the decision from the same step.
/// - Do not catch it. A workflow that catches it anyway cannot go on: every further step throws it
///   again, and the run waits even when the workflow returns or throws another exception.
/// - The constructor is public, so a test can run a workflow on a context of its own. The runner
///   waits only for an approval that the journal holds; an exception that a workflow creates fails
///   the run like any other one.
/// </remarks>
public sealed class WorkflowSuspendedException : Exception
{
    /// <param name="stepName">The name of the approval step as the journal records it.</param>
    /// <param name="waitUntil">The deadline of the approval.</param>
    public WorkflowSuspendedException(string stepName, DateTimeOffset waitUntil)
        : base($"Step '{stepName}' waits for a decision until {waitUntil:O}.")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stepName);

        StepName = stepName;
        WaitUntil = waitUntil;
    }

    /// <summary>
    /// The name of the approval step, as the journal records it.
    /// </summary>
    public string StepName { get; }

    /// <summary>
    /// The deadline of the approval.
    /// </summary>
    public DateTimeOffset WaitUntil { get; }
}
