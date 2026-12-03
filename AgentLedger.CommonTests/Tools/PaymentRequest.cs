namespace AgentLedger.CommonTests.Tools;

/// <summary>
/// The input of <see cref="FakePaymentTool"/>: charge an order.
/// </summary>
public sealed record PaymentRequest(string OrderId, decimal Amount);
