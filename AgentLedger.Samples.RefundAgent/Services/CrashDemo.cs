using AgentLedger.Samples.RefundAgent.Options;

namespace AgentLedger.Samples.RefundAgent.Services;

/// <summary>
/// Crashes the host on purpose, for the crash demo.
/// </summary>
/// <remarks>
/// - The crash comes right after the payment API was called for the configured order, before the
///   journal records the outcome of the call: the moment where a naive agent would pay the refund
///   a second time after a restart.
/// - <see cref="Environment.FailFast(string)"/> ends the process at once, without a graceful
///   shutdown, the way a killed container or a lost machine ends it.
/// </remarks>
public sealed class CrashDemo(DemoOptions options, ILogger<CrashDemo> logger)
{
    public void CrashIfDue(string orderId)
    {
        if (!string.Equals(orderId, options.CrashAfterPaymentOfOrder, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        logger.LogCritical("Crash demo: the host stops now, after the payment of {OrderId} and before the journal records it.", orderId);
        Environment.FailFast($"Crash demo: the host stopped after the payment of {orderId}.");
    }
}
