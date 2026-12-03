namespace AgentLedger.Common.Models;

/// <summary>
/// An exception as the journal keeps it: the type name and the message, without the stack trace,
/// because the journal outlives the process that threw.
/// </summary>
/// <param name="Type">The full name of the exception type.</param>
/// <param name="Message">The exception message.</param>
public sealed record RecordedError(string Type, string Message)
{
    /// <summary>
    /// Records an exception.
    /// </summary>
    public static RecordedError From(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return new RecordedError(exception.GetType().FullName ?? exception.GetType().Name, exception.Message);
    }
}
