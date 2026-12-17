namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;

/// <summary>
/// Whether a completed refund was paid.
/// </summary>
internal enum RefundOutcome
{
    /// <summary>
    /// The amount was paid back.
    /// </summary>
    Refunded,

    /// <summary>
    /// Nothing was paid, for example because an approver rejected the refund.
    /// </summary>
    NotRefunded
}
