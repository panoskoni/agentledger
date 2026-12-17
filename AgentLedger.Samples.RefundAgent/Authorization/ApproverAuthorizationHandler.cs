using AgentLedger.Samples.RefundAgent.Models;
using AgentLedger.Samples.RefundAgent.Services;
using Microsoft.AspNetCore.Authorization;

namespace AgentLedger.Samples.RefundAgent.Authorization;

/// <summary>
/// Lets an approver through to the endpoints of the <see cref="Constants.PolicyNames.Approver"/>
/// policy.
/// </summary>
internal sealed class ApproverAuthorizationHandler(RefundApprovers approvers) : AuthorizationHandler<ApproverRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ApproverRequirement requirement)
    {
        if (Caller.FromUser(context.User) is { } caller && approvers.Includes(caller))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
