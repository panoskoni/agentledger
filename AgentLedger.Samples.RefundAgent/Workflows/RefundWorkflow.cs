using System.Text.Json;
using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Models;
using AgentLedger.Samples.RefundAgent.Models;
using AgentLedger.Samples.RefundAgent.Options;
using AgentLedger.Samples.RefundAgent.Tools;
using Microsoft.Extensions.AI;

namespace AgentLedger.Samples.RefundAgent.Workflows;

/// <summary>
/// Reads a refund request with a model, looks the order up, asks a person above a threshold, then
/// pays the refund.
/// </summary>
/// <remarks>
/// Every call is a journaled step: a run that stops halfway resumes after its last recorded step,
/// and a payment whose answer was lost is checked at the payment API instead of being paid again.
/// </remarks>
public sealed class RefundWorkflow(
    IChatClient chatClient,
    LookUpOrderTool lookUpOrder,
    PayRefundTool payRefund,
    RefundOptions options) : IWorkflow<RefundRequest, RefundResult>
{
    public const string WorkflowName = "refund";
    public const string ReadRequestStepName = "read-request";
    public const string ApprovalStepName = "approve-refund";

    private const string Instructions =
        "You read refund requests of an online shop. Answer with the order id (such as order-1001), "
        + "the amount to refund in EUR as a number, and the reason in one sentence.";

    private static readonly ChatOptions s_readRequestOptions = new()
    {
        ResponseFormat = ChatResponseFormat.ForJsonSchema<RefundDetails>(JsonSerializerOptions.Web),
        Temperature = 0
    };

    public string Name => WorkflowName;

    public async Task<RefundResult> RunAsync(IWorkflowContext context, RefundRequest input, CancellationToken cancellationToken = default)
    {
        var response = await context.CallModelAsync(
            ReadRequestStepName,
            chatClient,
            [new ChatMessage(ChatRole.System, Instructions), new ChatMessage(ChatRole.User, input.Text)],
            s_readRequestOptions,
            cancellationToken: cancellationToken);

        // Read outside a step, because it depends only on the journaled response, so it gives the
        // same details on every resume.
        var details = JsonSerializer.Deserialize<RefundDetails>(response.Text, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("The model answered without the details of the refund.");

        var order = await context.CallToolAsync(lookUpOrder, details.OrderId, cancellationToken);
        if (order is null)
        {
            return RefundResult.NotRefunded(details, $"The shop has no order {details.OrderId}.");
        }

        if (details.Amount <= 0 || details.Amount > order.Total)
        {
            return RefundResult.NotRefunded(details, $"A refund of {details.Amount} EUR does not fit order {order.OrderId} of {order.Total} EUR.");
        }

        string? approvedBy = null;
        if (details.Amount > options.ApprovalThreshold)
        {
            var decision = await context.WaitForApprovalAsync(
                ApprovalStepName,
                $"Refund {details.Amount} EUR of order {order.OrderId}: {details.Reason}",
                options.ApprovalExpiresAfter,
                cancellationToken);
            if (decision is ApprovalDecision.Rejected)
            {
                return RefundResult.NotRefunded(details, $"Rejected by {decision.DecidedBy}.");
            }

            approvedBy = decision.DecidedBy;
        }

        var receipt = await context.CallToolAsync(payRefund, new RefundPayment(order.OrderId, details.Amount), cancellationToken);

        return RefundResult.Refunded(details, receipt, approvedBy);
    }
}
