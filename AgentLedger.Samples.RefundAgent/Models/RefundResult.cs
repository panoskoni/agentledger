namespace AgentLedger.Samples.RefundAgent.Models;

/// <summary>
/// How a refund ended.
/// </summary>
/// <param name="Outcome"><c>Refunded</c> or <c>NotRefunded</c>.</param>
/// <param name="OrderId">The order, as the model read it.</param>
/// <param name="Amount">The amount in EUR, as the model read it.</param>
/// <param name="ChargeId">The charge of a refund that was paid.</param>
/// <param name="Explanation">Why the refund was not paid, or who approved it.</param>
public sealed record RefundResult(string Outcome, string OrderId, decimal Amount, string? ChargeId, string Explanation)
{
    public static RefundResult Refunded(RefundDetails details, PaymentReceipt receipt, string? approvedBy)
    {
        return new RefundResult("Refunded", details.OrderId, details.Amount, receipt.ChargeId, approvedBy is null ? "Below the approval threshold." : $"Approved by {approvedBy}.");
    }

    public static RefundResult NotRefunded(RefundDetails details, string explanation)
    {
        return new RefundResult("NotRefunded", details.OrderId, details.Amount, ChargeId: null, explanation);
    }
}
