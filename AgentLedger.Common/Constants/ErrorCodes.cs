namespace AgentLedger.Common.Constants;

/// <summary>
/// Every error code AgentLedger can raise.
/// </summary>
/// <remarks>
/// - The format is <c>AGL</c>, then <c>C</c> for a caller mistake or <c>S</c> for an internal
///   failure, then a 4-digit error and a 2-digit variant, for example <c>AGLC0101-01</c>.
/// - A code is added together with the feature that raises it, and the same code is added to
///   <c>ErrorCodes.json</c>; a test fails when the two disagree.
/// </remarks>
public static class ErrorCodes
{
}
