using AgentLedger.Common.Models;

namespace AgentLedger.Core.Exceptions;

/// <summary>
/// Raised when a resumed run reaches a step that failed before, so the run fails again with the
/// recorded error instead of running the step a second time.
/// </summary>
internal sealed class ReplayedStepFailureException(RecordedError error)
    : Exception(error.Message)
{
    public RecordedError Error { get; } = error;
}
