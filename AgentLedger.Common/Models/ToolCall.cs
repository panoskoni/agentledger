namespace AgentLedger.Common.Models;

/// <summary>
/// One call of a tool, as the tool sees it.
/// </summary>
/// <param name="RunId">The run the call belongs to.</param>
/// <param name="StepName">The name of the step, with <c>#n</c> appended for the n-th repeat of a name.</param>
/// <param name="IdempotencyKey">
/// <c>{runId}:{stepName}</c>. It is the same on every attempt and every resume, so a target that
/// deduplicates sees one request; send it with every call that writes.
/// </param>
/// <param name="Attempt">The attempt, starting at 1.</param>
public sealed record ToolCall(Guid RunId, string StepName, string IdempotencyKey, int Attempt);
