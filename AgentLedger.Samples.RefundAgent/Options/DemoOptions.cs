namespace AgentLedger.Samples.RefundAgent.Options;

/// <summary>
/// The switch of the crash demo.
/// </summary>
public sealed class DemoOptions
{
    public const string SectionName = "Demo";

    /// <summary>
    /// The order whose refund crashes the host right after the payment API charged it, before the
    /// journal recorded the call; <c>null</c> for no crash. The compose file sets it to
    /// <c>order-1002</c>.
    /// </summary>
    public string? CrashAfterPaymentOfOrder { get; init; }
}
