using Microsoft.AspNetCore.Authorization;

namespace AgentLedger.Samples.RefundAgent.Authorization;

/// <summary>
/// The caller must be one of the approvers of <c>Refunds:Approvers</c>.
/// </summary>
internal sealed class ApproverRequirement : IAuthorizationRequirement;
