using AgentLedger.Samples.RefundAgent.Models;
using AgentLedger.Samples.RefundAgent.Options;

namespace AgentLedger.Samples.RefundAgent.Services;

/// <summary>
/// Tells whether a caller is one of the approvers of <c>Refunds:Approvers</c>.
/// </summary>
internal sealed class RefundApprovers(RefundOptions options)
{
    public bool Includes(Caller caller)
    {
        // Subjects are opaque ids, so they are compared exactly.
        return options.Approvers.Contains(caller.Id, StringComparer.Ordinal);
    }
}
