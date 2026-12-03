using AgentLedger.Common.Models;

namespace AgentLedger.EntityFrameworkCore.Entities;

/// <summary>
/// A row of the <c>runs</c> table: a run, its lease and its fencing token.
/// </summary>
internal sealed class RunEntity
{
    public Guid RunId { get; set; }

    public string WorkflowName { get; set; } = string.Empty;

    public string InputJson { get; set; } = string.Empty;

    public RunStatus Status { get; set; }

    public string? OutputJson { get; set; }

    public string? ErrorType { get; set; }

    public string? ErrorMessage { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? WaitUntil { get; set; }

    public string? TraceParent { get; set; }

    public string? LeaseOwner { get; set; }

    public DateTimeOffset? LeaseExpiresAt { get; set; }

    public long FencingToken { get; set; }
}
