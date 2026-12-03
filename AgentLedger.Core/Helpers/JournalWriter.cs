using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;

namespace AgentLedger.Core.Helpers;

/// <summary>
/// Writes to the journal store and turns a failure of the store into <c>AGLS0201-01</c>.
/// </summary>
/// <remarks>
/// A store that fails is not a failure of the workflow: the runner passes the exception on and the
/// run stays running, so it can be resumed once the store works again. The codes a store raises
/// itself, such as a taken position, pass through unchanged.
/// </remarks>
internal static class JournalWriter
{
    /// <param name="write">The call to the store.</param>
    /// <param name="description">What is written, for the error message, for example "step 'charge' of run ...".</param>
    public static async Task WriteAsync(Func<Task> write, string description)
    {
        try
        {
            await write();
        }
        catch (Exception exception) when (exception is not AgentLedgerException)
        {
            throw new AgentLedgerException(
                ErrorCodes.JournalWriteFailed,
                $"The journal store failed to write {description}; the run stays running and can be resumed once the store works again.",
                exception);
        }
    }
}
