namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;

/// <summary>
/// How many of the newest refunds are in each status; it holds no personal data, so any caller
/// with the scope of the API may read it.
/// </summary>
/// <param name="Total">The refunds counted.</param>
/// <param name="Running">The refunds that are running.</param>
/// <param name="Waiting">The refunds that wait for an approval.</param>
/// <param name="Completed">The refunds that completed, paid or not.</param>
/// <param name="Failed">The refunds that failed.</param>
/// <param name="OutcomeUnknown">The refunds whose payment outcome is unknown.</param>
/// <param name="Expired">The refunds whose approval expired.</param>
/// <param name="SampleSize">The most refunds counted: only the newest ones are read.</param>
internal sealed record RefundSummaryResponse(
    int Total,
    int Running,
    int Waiting,
    int Completed,
    int Failed,
    int OutcomeUnknown,
    int Expired,
    int SampleSize);
