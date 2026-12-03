using System.Text.Json.Serialization;

namespace AgentLedger.Common.Models;

/// <summary>
/// What a person decided about an approval a run waits for.
/// </summary>
/// <remarks>
/// The decision is stored as the result of the approval step, with its kind in the
/// <c>$decision</c> property, so a resumed run reads back the same case.
/// </remarks>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$decision")]
[JsonDerivedType(typeof(Approved), "approved")]
[JsonDerivedType(typeof(Rejected), "rejected")]
public abstract record ApprovalDecision
{
    private ApprovalDecision()
    {
    }

    /// <summary>
    /// Who decided, as the host knows the person, for example an e-mail address.
    /// </summary>
    public required string DecidedBy { get; init; }

    /// <summary>
    /// Why, in the words of the person.
    /// </summary>
    public string? Comment { get; init; }

    /// <summary>
    /// The person approved; the workflow goes on.
    /// </summary>
    public sealed record Approved : ApprovalDecision;

    /// <summary>
    /// The person rejected; the workflow decides what follows.
    /// </summary>
    public sealed record Rejected : ApprovalDecision;
}
