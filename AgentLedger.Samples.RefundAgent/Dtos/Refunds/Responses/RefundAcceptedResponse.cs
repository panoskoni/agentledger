namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;

/// <summary>
/// The run of a refund that was accepted; the background resumer executes it.
/// </summary>
internal sealed record RefundAcceptedResponse(Guid RunId);
