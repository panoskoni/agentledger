using System.Collections.Frozen;
using System.Reflection;
using AgentLedger.Common.Constants;

namespace AgentLedger.Common.Exceptions;

/// <summary>
/// The exception AgentLedger throws for every failure it can name.
/// </summary>
/// <remarks>
/// - <see cref="ErrorCode"/> is always one of the constants in <see cref="ErrorCodes"/>, and every
///   code is listed in <c>ErrorCodes.json</c>. A caller catches it and reacts to the code without
///   parsing the message.
/// - The constructor is public for the authors of an <see cref="Abstractions.IJournalStore"/>, whose
///   contract asks for some of these codes, and for tests that stand in for the library. A host and
///   a workflow throw exceptions of their own: one that the code of a workflow creates fails its
///   run like any other exception.
/// - Normal outcomes, including an unknown outcome of a tool call, are returned as records and
///   never thrown.
/// </remarks>
public sealed class AgentLedgerException : Exception
{
    // Read from the constants, so a new code needs no second list. ErrorCodes holds nothing else.
    private static readonly FrozenSet<string> s_registeredCodes = typeof(ErrorCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (string)field.GetRawConstantValue()!)
        .ToFrozenSet(StringComparer.Ordinal);

    /// <param name="errorCode">One of the constants in <see cref="ErrorCodes"/>.</param>
    /// <param name="message">What went wrong, for a person; a caller reads the code instead.</param>
    /// <param name="innerException">The cause, if there is one.</param>
    /// <exception cref="ArgumentException">The code is not one of <see cref="ErrorCodes"/>, so nobody could look it up.</exception>
    public AgentLedgerException(string errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        if (!s_registeredCodes.Contains(errorCode))
        {
            throw new ArgumentException($"'{errorCode}' is not an error code of AgentLedger; use one of the constants in {nameof(ErrorCodes)}.", nameof(errorCode), innerException);
        }

        ErrorCode = errorCode;
    }

    /// <summary>
    /// The error code, for example <c>AGLC0101-01</c>.
    /// </summary>
    public string ErrorCode { get; }
}
