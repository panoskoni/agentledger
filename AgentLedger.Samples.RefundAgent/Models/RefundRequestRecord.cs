namespace AgentLedger.Samples.RefundAgent.Models;

/// <summary>
/// Who asked for a refund, and what they wrote; the run of the refund is in the journal under the
/// same id.
/// </summary>
/// <param name="RunId">The id of the run of the refund.</param>
/// <param name="OwnerId">The caller id of the person or machine that asked for the refund.</param>
/// <param name="OwnerName">The name of the owner when the request was made.</param>
/// <param name="Text">The refund request as it was written.</param>
/// <param name="CreatedAt">The time the request was accepted.</param>
internal sealed record RefundRequestRecord(Guid RunId, string OwnerId, string OwnerName, string Text, DateTimeOffset CreatedAt);
