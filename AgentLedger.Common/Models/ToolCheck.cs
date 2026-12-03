namespace AgentLedger.Common.Models;

/// <summary>
/// What the check of a tool found out about a call whose outcome was unknown.
/// </summary>
/// <typeparam name="TOutput">The output of the tool.</typeparam>
public abstract record ToolCheck<TOutput>
{
    private ToolCheck()
    {
    }

    /// <summary>
    /// The call took effect; the step completes with <paramref name="Output"/>.
    /// </summary>
    /// <param name="Output">The output of the call, as the target knows it.</param>
    public sealed record Done(TOutput Output) : ToolCheck<TOutput>;

    /// <summary>
    /// The call did not take effect and never will; the step fails with <c>StepFailedException</c>,
    /// and the workflow decides whether to call the tool again under another step name.
    /// </summary>
    /// <remarks>
    /// Answer it only when the call can no longer take effect, for example when the target confirmed
    /// that it voided the idempotency key. A call made again gets another key, so a first request
    /// that is still on its way would take effect as well; when that is possible, answer
    /// <see cref="Unknown"/>.
    /// </remarks>
    public sealed record NotDone : ToolCheck<TOutput>;

    /// <summary>
    /// The check cannot tell; the run stops with <see cref="RunStatus.OutcomeUnknown"/>.
    /// </summary>
    public sealed record Unknown : ToolCheck<TOutput>;
}
