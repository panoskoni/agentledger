using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Models;
using AgentLedger.Samples.RefundAgent.Models;
using AgentLedger.Samples.RefundAgent.Services;

namespace AgentLedger.Samples.RefundAgent.Tools;

/// <summary>
/// Looks an order up in the shop. A lookup changes nothing, so it is safe to retry.
/// </summary>
public sealed class LookUpOrderTool(OrderCatalog orders) : ITool<string, Order?>
{
    public const string ToolName = "look-up-order";

    public string Name => ToolName;

    public ToolPolicy Policy => ToolPolicy.SafeToRetry;

    public Task<Order?> InvokeAsync(string input, ToolCall call, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(orders.Find(input));
    }
}
