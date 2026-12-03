namespace AgentLedger.Common.Models;

/// <summary>
/// An exception as the journal keeps it: the type name and the message, without the stack trace,
/// because the journal outlives the process that threw.
/// </summary>
/// <remarks>
/// The message is stored as the exception has it. Messages of tools, HTTP clients and databases
/// can contain connection strings, tokens or personal data, and the journal, the run and the logs
/// keep them; throw exceptions whose messages are safe to store from the steps of a workflow.
/// </remarks>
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
