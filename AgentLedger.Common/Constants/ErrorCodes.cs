namespace AgentLedger.Common.Constants;

/// <summary>
/// Every error code AgentLedger can raise.
/// </summary>
/// <remarks>
/// - The format is <c>AGL</c>, then <c>C</c> for a caller mistake or <c>S</c> for an internal
///   failure, then a 4-digit error and a 2-digit variant, for example <c>AGLC0101-01</c>.
/// - A code is added together with the feature that raises it, and the same code is added to
///   <c>ErrorCodes.json</c>; a test fails when the two disagree.
/// - Every code is public and part of the public API, so a caller can match on it, log it and
///   quote it to support.
/// </remarks>
public static class ErrorCodes
{
    /// <summary>
    /// No workflow is registered under the name stored on the run.
    /// </summary>
    public const string WorkflowNotRegistered = "AGLC0101-01";

    /// <summary>
    /// A type registered as a workflow does not implement <c>IWorkflow&lt;TInput, TOutput&gt;</c>
    /// exactly once.
    /// </summary>
    public const string WorkflowTypeInvalid = "AGLC0101-02";

    /// <summary>
    /// Two registered workflows use the same name, so a run could not tell them apart.
    /// </summary>
    public const string WorkflowNameDuplicated = "AGLC0101-03";

    /// <summary>
    /// The workflow code no longer matches the steps recorded in the journal.
    /// </summary>
    public const string JournalMismatch = "AGLC0201-01";

    /// <summary>
    /// A value of the journal, such as a step result or the input of a run, cannot be read as the type
    /// the code expects, or would lose a part of itself in JSON. Nothing is lost: a run that exists
    /// stays running and goes on once the type can read and write the value.
    /// </summary>
    public const string StepResultUnreadable = "AGLC0202-01";

    /// <summary>
    /// No run exists with the requested id.
    /// </summary>
    public const string RunNotFound = "AGLC0301-01";

    /// <summary>
    /// The run is executing already, in this runner or under the lease of another host, so a second
    /// caller would run its next step a second time.
    /// </summary>
    public const string RunAlreadyActive = "AGLC0302-01";

    /// <summary>
    /// A decision arrived for a run that does not wait for one.
    /// </summary>
    public const string RunNotWaiting = "AGLC0303-01";

    /// <summary>
    /// No step of the run waits for an approval under the given name; it may have its decision
    /// already.
    /// </summary>
    public const string ApprovalNotWaiting = "AGLC0303-02";

    /// <summary>
    /// The decision arrived after the approval expired; the run ends as expired instead.
    /// </summary>
    public const string ApprovalExpired = "AGLC0303-03";

    /// <summary>
    /// A settlement arrived for a step whose outcome is not unknown.
    /// </summary>
    public const string OutcomeNotUnknown = "AGLC0304-01";

    /// <summary>
    /// A settlement gives an output of another type than the tool returns.
    /// </summary>
    public const string SettlementOutputMismatch = "AGLC0304-02";

    /// <summary>
    /// The run id a caller chose belongs to a run of another workflow or with another input.
    /// </summary>
    public const string RunIdConflict = "AGLC0305-01";

    /// <summary>
    /// The policy of a tool or the budget of a model call cannot be applied: a retry budget is out
    /// of range, or a tool that is not safe to retry has a budget of more than one attempt.
    /// </summary>
    public const string ToolPolicyInvalid = "AGLC0401-01";

    /// <summary>
    /// A tool declares that it is checkable but does not implement <c>ICheckableTool</c>.
    /// </summary>
    public const string ToolCheckMissing = "AGLC0401-02";

    /// <summary>
    /// The chat client of a model call invokes functions itself, so the tool calls of the model
    /// would run inside one step, outside the tool safety rules.
    /// </summary>
    public const string ChatClientInvokesFunctions = "AGLC0402-01";

    /// <summary>
    /// Another writer already recorded a step at the same position of the run.
    /// </summary>
    public const string StepPositionTaken = "AGLS0101-01";

    /// <summary>
    /// A step was appended after a position that has no step yet, so the journal would have a gap.
    /// </summary>
    public const string StepOutOfOrder = "AGLS0101-02";

    /// <summary>
    /// The outcome of a step was to replace its started, waiting or unknown record, but the position
    /// holds no such step with that name; another writer recorded the outcome first.
    /// </summary>
    public const string StepNotStarted = "AGLS0101-03";

    /// <summary>
    /// The journal holds a step in a state the replay cannot continue from.
    /// </summary>
    public const string UnexpectedStepState = "AGLS0102-01";

    /// <summary>
    /// The journal store failed to write a step or the outcome of a run; the run stays running.
    /// </summary>
    public const string JournalWriteFailed = "AGLS0201-01";

    /// <summary>
    /// The lease of this host on the run ended: it expired without a renewal, or another host took it
    /// over. This host stopped working on the run, which stays running for the next host.
    /// </summary>
    public const string LeaseLost = "AGLS0301-01";
}
