namespace AgentLedger.Samples.RefundAgent.Options;

/// <summary>
/// When a refund needs a person to approve it, how long that person has, and who may decide.
/// </summary>
public sealed class RefundOptions
{
    public const string SectionName = "Refunds";

    /// <summary>
    /// Refunds above this amount in EUR wait for an approval. 100 by default.
    /// </summary>
    public decimal ApprovalThreshold { get; init; } = 100m;

    /// <summary>
    /// How long a person has to decide on a refund. 1 day by default.
    /// </summary>
    // A working day, so a refund requested in the evening can be approved the next morning.
    public TimeSpan ApprovalExpiresAfter { get; init; } = TimeSpan.FromDays(1);

    /// <summary>
    /// The callers who may see every refund, approve or reject refunds and settle unknown payments:
    /// the <c>sub</c> of a user, or <c>client:</c> and the <c>client_id</c> of a machine caller.
    /// Nobody by default.
    /// </summary>
    public string[] Approvers { get; init; } = [];
}
