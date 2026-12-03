namespace AgentLedger.Samples.RefundAgent.Data.Entities;

/// <summary>
/// A row of the <c>requests</c> table: who asked for the refund of a run.
/// </summary>
internal sealed class RefundRequestEntity
{
    public Guid RunId { get; set; }

    public string OwnerId { get; set; } = string.Empty;

    public string OwnerName { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}
