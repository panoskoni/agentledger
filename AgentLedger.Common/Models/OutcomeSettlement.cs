namespace AgentLedger.Common.Models;

/// <summary>
/// What a person found out about a call whose outcome stayed unknown, for example by looking at
/// the payment provider's dashboard.
/// </summary>
/// <typeparam name="TOutput">The output of the tool.</typeparam>
public abstract record OutcomeSettlement<TOutput>
{
    private OutcomeSettlement()
    {
    }

    /// <summary>
    /// Who settled the outcome, as the host knows the person.
    /// </summary>
    public required string SettledBy { get; init; }

    /// <summary>
    /// The call took effect; the step completes with <see cref="Output"/>, and the workflow goes on
    /// as if the call had answered.
    /// </summary>
    public sealed record TookEffect : OutcomeSettlement<TOutput>
    {
        /// <summary>
        /// The output of the call, as the target knows it.
        /// </summary>
        public required TOutput Output { get; init; }
    }

    /// <summary>
    /// The call did not take effect; the step fails with <c>StepFailedException</c>, and the workflow
    /// decides what follows.
    /// </summary>
    public sealed record DidNotTakeEffect : OutcomeSettlement<TOutput>
    {
        /// <summary>
        /// How the person knows, stored in the error of the step.
        /// </summary>
        public required string Reason { get; init; }
    }
}
