namespace AgentLedger.Common.Exceptions;

/// <summary>
/// The exception AgentLedger throws for every failure it can name.
/// </summary>
/// <remarks>
/// - <see cref="ErrorCode"/> is one of the constants in <see cref="Constants.ErrorCodes"/>, and
///   every code is listed in <c>ErrorCodes.json</c>, so a caller can react to a failure without
///   parsing the message.
/// - Normal outcomes, including an unknown outcome of a tool call, are returned as records and
///   never thrown.
/// </remarks>
public class AgentLedgerException(string errorCode, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>
    /// The error code, for example <c>AGLC0101-01</c>.
    /// </summary>
    public string ErrorCode { get; } = errorCode;
}
