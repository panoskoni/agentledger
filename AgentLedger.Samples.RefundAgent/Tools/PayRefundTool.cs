using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Models;
using AgentLedger.Samples.RefundAgent.Models;
using AgentLedger.Samples.RefundAgent.Services;

namespace AgentLedger.Samples.RefundAgent.Tools;

/// <summary>
/// Pays a refund through the payment API.
/// </summary>
/// <remarks>
/// - The API charges every call, so the tool is never retried; its charges can be listed by
///   idempotency key, so it is checkable: a call whose answer was lost is checked, not repeated.
/// - The check answers <c>NotDone</c> only when the API lists no charge, which is certain here: the
///   API records a charge before it answers, and the check runs only after the call ended.
/// </remarks>
public sealed class PayRefundTool(PaymentsClient payments, CrashDemo crashDemo) : ICheckableTool<RefundPayment, PaymentReceipt>
{
    public const string ToolName = "pay-refund";

    public string Name => ToolName;

    // One attempt, because a second call would be a second charge. 5 seconds: the API answers in
    // milliseconds when it answers on time, and its late answers come after 15.
    public ToolPolicy Policy { get; } = new(ToolSafety.Checkable, new RetryBudget(MaxAttempts: 1, AttemptTimeout: TimeSpan.FromSeconds(5), BaseDelay: TimeSpan.Zero));

    public async Task<PaymentReceipt> InvokeAsync(RefundPayment input, ToolCall call, CancellationToken cancellationToken = default)
    {
        try
        {
            return await payments.ChargeAsync(input, call.IdempotencyKey, cancellationToken);
        }
        finally
        {
            // After the call, whether it answered or timed out, and before the journal records it.
            crashDemo.CrashIfDue(input.OrderId);
        }
    }

    public async Task<ToolCheck<PaymentReceipt>> CheckAsync(RefundPayment input, ToolCall call, CancellationToken cancellationToken = default)
    {
        var charges = await payments.FindChargesAsync(call.IdempotencyKey, cancellationToken);

        return charges.Count == 0 ? new ToolCheck<PaymentReceipt>.NotDone() : new ToolCheck<PaymentReceipt>.Done(charges[0]);
    }
}
