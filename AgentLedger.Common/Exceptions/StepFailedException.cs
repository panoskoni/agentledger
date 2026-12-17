using AgentLedger.Common.Models;

namespace AgentLedger.Common.Exceptions;

/// <summary>
/// Thrown by a step whose action failed, on the first attempt and on every replay of the run, so a
/// workflow that catches it takes the same branch every time.
/// </summary>
/// <remarks>
/// - Catch this type, not the type of the original exception: on a replay the original exception
///   no longer exists, only <see cref="Error"/>, which the journal keeps.
/// - A workflow that does not catch it fails, and the run stores <see cref="Error"/>.
/// - <see cref="Exception.InnerException"/> is the original exception on the first attempt and
///   <c>null</c> on a replay.
/// - The constructor is public, so a test can run a workflow on a context of its own that fails a
///   step.
/// </remarks>
public sealed class StepFailedException : Exception
{
    /// <param name="stepName">The name of the step as the journal records it.</param>
    /// <param name="error">The error as the journal records it.</param>
    /// <param name="innerException">The original exception, on the first attempt.</param>
    public StepFailedException(string stepName, RecordedError error, Exception? innerException = null)
        : base($"Step '{stepName}' failed with {error?.Type}: {error?.Message}", innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stepName);
        ArgumentNullException.ThrowIfNull(error);

        StepName = stepName;
        Error = error;
    }

    /// <summary>
    /// The name of the step as the journal records it, including <c>#n</c> for a repeated name.
    /// </summary>
    public string StepName { get; }

    /// <summary>
    /// The error of the step, as the journal records it.
    /// </summary>
    public RecordedError Error { get; }
}
