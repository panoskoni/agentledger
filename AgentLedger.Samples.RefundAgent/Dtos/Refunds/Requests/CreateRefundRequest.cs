namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Requests;

/// <summary>
/// A refund request as the customer wrote it, for example "Please refund 40 EUR for order-1001, the parcel arrived damaged."
/// </summary>
internal sealed record CreateRefundRequest(string Text);
