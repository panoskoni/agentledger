using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Models;
using AgentLedger.CommonTests.Fakes;

namespace AgentLedger.CommonTests.Workflows;

/// <summary>
/// Looks an order up, waits for a person to approve the refund, and pays it only when approved.
/// The body of the lookup counts as step 0 and the payment as step 1 in the
/// <see cref="StepCounter"/>, so a test can prove that neither ran twice around the wait.
/// </summary>
public sealed class RefundApprovalWorkflow(StepCounter counter) : IWorkflow<decimal, string>
{
    public const string WorkflowName = "refund-approval";
    public const string ApprovalName = "approve-refund";

    /// <summary>
    /// How long the person has to decide.
    /// </summary>
    public static readonly TimeSpan ExpiresAfter = TimeSpan.FromDays(1);

    public string Name => WorkflowName;

    /// <summary>
    /// The id of the last run this instance executed.
    /// </summary>
    public Guid LastRunId { get; private set; }

    public async Task<string> RunAsync(IWorkflowContext context, decimal amount, CancellationToken cancellationToken = default)
    {
        LastRunId = context.RunId;

        await context.StepAsync("look-up-order", _ =>
        {
            counter.Increment(0);
            return Task.CompletedTask;
        }, cancellationToken);

        var decision = await context.WaitForApprovalAsync(ApprovalName, $"Refund {amount} EUR for order-1.", ExpiresAfter, cancellationToken);
        if (decision is ApprovalDecision.Rejected)
        {
            return $"not refunded, rejected by {decision.DecidedBy}";
        }

        await context.StepAsync("pay-refund", _ =>
        {
            counter.Increment(1);
            return Task.CompletedTask;
        }, cancellationToken);

        return $"refunded, approved by {decision.DecidedBy}";
    }
}
