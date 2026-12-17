using Microsoft.AspNetCore.Authorization;

namespace AgentLedger.Samples.RefundAgent.Authorization;

/// <summary>
/// The caller must be a user and one of the approvers of <c>Refunds:Approvers</c>.
/// </summary>
internal sealed class ApproverRequirement : IAuthorizationRequirement;
