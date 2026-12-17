using AgentLedger.Samples.RefundAgent.Models;
using AgentLedger.Samples.RefundAgent.Options;

namespace AgentLedger.Samples.RefundAgent.Services;

/// <summary>
/// Tells whether a caller is one of the approvers of <c>Refunds:Approvers</c>. A machine never is.
/// </summary>
internal sealed class RefundApprovers(RefundOptions options)
{
    public bool Includes(Caller caller)
    {
        // The startup check sees only the configured names; this one sees the token. Subjects are opaque
        // ids, so they are compared exactly.
        return !caller.IsMachine && options.Approvers.Contains(caller.Id, StringComparer.Ordinal);
    }
}
