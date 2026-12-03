namespace AgentLedger.Common.Exceptions;

/// <summary>
/// The exception AgentLedger throws for every failure it can name.
/// </summary>
/// <remarks>
/// - Only the library creates it, so <see cref="ErrorCode"/> is always one of the constants in
///   <see cref="Constants.ErrorCodes"/>, and every code is listed in <c>ErrorCodes.json</c>. A
///   caller catches it and reacts to the code without parsing the message.
/// - Normal outcomes, including an unknown outcome of a tool call, are returned as records and
///   never thrown.
/// </remarks>
public sealed class AgentLedgerException : Exception
{
    internal AgentLedgerException(string errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);

        ErrorCode = errorCode;
    }

    /// <summary>
    /// The error code, for example <c>AGLC0101-01</c>.
    /// </summary>
    public string ErrorCode { get; }
}
