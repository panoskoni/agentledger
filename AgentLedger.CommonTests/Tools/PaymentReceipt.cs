namespace AgentLedger.CommonTests.Tools;

/// <summary>
/// The output of <see cref="FakePaymentTool"/>: one charge, with the idempotency key it was made
/// with, so its check can find it.
/// </summary>
public sealed record PaymentReceipt(string PaymentId, string OrderId, decimal Amount, string IdempotencyKey);
