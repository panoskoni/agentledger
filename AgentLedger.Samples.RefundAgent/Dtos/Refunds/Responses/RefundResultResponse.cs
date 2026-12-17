using AgentLedger.Samples.RefundAgent.Models;

namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;

/// <summary>
/// How a completed refund ended.
/// </summary>
/// <param name="Outcome">Whether the refund was paid.</param>
/// <param name="OrderId">The order, as the model read it.</param>
/// <param name="Amount">The amount in EUR, as the model read it.</param>
/// <param name="ChargeId">The charge of a refund that was paid.</param>
/// <param name="Explanation">Why the refund was not paid, or who approved it.</param>
// Apart from RefundResult, because that record is the output of the run in the journal: a change of
// the API must not change what the journal holds.
internal sealed record RefundResultResponse(RefundOutcome Outcome, string OrderId, decimal Amount, string? ChargeId, string Explanation)
{
    public static RefundResultResponse FromResult(RefundResult result)
    {
        return new RefundResultResponse(Enum.Parse<RefundOutcome>(result.Outcome), result.OrderId, result.Amount, result.ChargeId, result.Explanation);
    }
}
