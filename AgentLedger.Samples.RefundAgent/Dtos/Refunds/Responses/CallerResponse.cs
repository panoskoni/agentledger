namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;

/// <summary>
/// Who the caller is to the refund API.
/// </summary>
/// <param name="CallerId">The <c>sub</c> of a user, or <c>client:</c> and the <c>client_id</c> of a machine caller.</param>
/// <param name="Name">The name of the caller.</param>
/// <param name="CanApprove">Whether the caller may approve refunds and settle payments.</param>
internal sealed record CallerResponse(string CallerId, string Name, bool CanApprove);
