using AgentLedger.Common.Models;

namespace AgentLedger.Common.Exceptions;

/// <summary>
/// Thrown when the call of a tool that is not safe to retry ended without an answer, and no check
/// could tell whether it took effect.
/// </summary>
/// <remarks>
/// - The runner stops the run with <see cref="RunStatus.OutcomeUnknown"/> and stores
///   <see cref="Error"/> on it. Do not catch it: a workflow that goes on would act as if the call
///   had failed or succeeded, and nobody knows which.
/// - A workflow that catches it anyway cannot go on: every further step throws it again, and the
///   run ends with the unknown outcome even when the workflow returns or throws another exception.
/// - A replay of the step throws it again.
/// </remarks>
public sealed class ToolOutcomeUnknownException : Exception
{
    internal ToolOutcomeUnknownException(string stepName, RecordedError error, Exception? innerException = null)
        : base($"The outcome of step '{stepName}' is unknown after {error.Type}: {error.Message}", innerException)
    {
        StepName = stepName;
        Error = error;
    }

    /// <summary>
    /// The name of the step as the journal records it, including <c>#n</c> for a repeated name.
    /// </summary>
    public string StepName { get; }

    /// <summary>
    /// The error of the call, as the journal records it.
    /// </summary>
    public RecordedError Error { get; }
}
