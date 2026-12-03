namespace AgentLedger.Common.Exceptions;

/// <summary>
/// Thrown by a tool when the target answered that the call did nothing, for example with a 4xx
/// response.
/// </summary>
/// <remarks>
/// - The step fails like any step that throws, with <see cref="StepFailedException"/>; nothing is
///   retried or checked, because the answer is certain.
/// - Any other exception of a tool that is not safe to retry means that the outcome of the call is
///   unknown, so throw this one only when the target said so.
/// - Unlike <see cref="AgentLedgerException"/>, tool authors create it, so its constructors are
///   public.
/// </remarks>
public sealed class ToolRejectedException : Exception
{
    public ToolRejectedException(string message)
        : base(message)
    {
    }

    public ToolRejectedException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
