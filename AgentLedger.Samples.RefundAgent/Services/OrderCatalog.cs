using AgentLedger.Samples.RefundAgent.Models;

namespace AgentLedger.Samples.RefundAgent.Services;

/// <summary>
/// The orders of the demo shop, fixed in code, so the sample needs no shop database.
/// </summary>
/// <remarks>
/// - <c>order-1001</c> (40 EUR) is refunded at once, below the approval threshold.
/// - <c>order-1002</c> (60 EUR) is the order of the crash demo.
/// - <c>order-1003</c> (450 EUR) needs a person to approve its refund.
/// - <c>order-1004</c> (80 EUR) is the order whose payment stays unknown until a person settles it: the
///   compose file makes the payment API charge it and then answer neither the charge nor the checks.
/// </remarks>
public sealed class OrderCatalog
{
    private static readonly Dictionary<string, Order> s_orders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["order-1001"] = new Order("order-1001", CustomerId: "customer-17", Total: 40m),
        ["order-1002"] = new Order("order-1002", CustomerId: "customer-23", Total: 60m),
        ["order-1003"] = new Order("order-1003", CustomerId: "customer-42", Total: 450m),
        ["order-1004"] = new Order("order-1004", CustomerId: "customer-58", Total: 80m)
    };

    public Order? Find(string orderId)
    {
        return s_orders.GetValueOrDefault(orderId);
    }
}
