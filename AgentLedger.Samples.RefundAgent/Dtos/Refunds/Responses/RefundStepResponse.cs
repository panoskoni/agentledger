namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;

/// <summary>
/// One step of a refund run, as the journal holds it.
/// </summary>
internal sealed record RefundStepResponse(int Sequence, string Name, string Status, string? Request, DateTimeOffset? WaitUntil);
