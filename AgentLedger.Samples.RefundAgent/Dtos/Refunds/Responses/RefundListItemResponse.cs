using AgentLedger.Common.Models;

namespace AgentLedger.Samples.RefundAgent.Dtos.Refunds.Responses;

/// <summary>
/// One refund in a list.
/// </summary>
/// <param name="RunId">The id of the run.</param>
/// <param name="Text">The refund request as it was written.</param>
/// <param name="Status">The status of the run.</param>
/// <param name="RequestedBy">The name of the caller who asked for the refund.</param>
/// <param name="CreatedAt">The time the request was accepted.</param>
/// <param name="UpdatedAt">The time the run last changed state.</param>
internal sealed record RefundListItemResponse(
    Guid RunId,
    string Text,
    RunStatus Status,
    string RequestedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
