using AgentLedger.Common.Models;

namespace AgentLedger.EntityFrameworkCore.Entities;

/// <summary>
/// A row of the <c>steps</c> table.
/// </summary>
internal sealed class StepEntity
{
    public Guid RunId { get; set; }

    public int Sequence { get; set; }

    public string Name { get; set; } = string.Empty;

    public StepStatus Status { get; set; }

    public string? ResultJson { get; set; }

    public string? ErrorType { get; set; }

    public string? ErrorMessage { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public DateTimeOffset? WaitUntil { get; set; }

    public string? Request { get; set; }

    public string? OutputType { get; set; }
}
