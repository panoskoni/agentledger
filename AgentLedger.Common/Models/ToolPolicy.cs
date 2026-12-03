namespace AgentLedger.Common.Models;

/// <summary>
/// The safety of a tool and the budgets of its calls and checks.
/// </summary>
/// <remarks>
/// - Start from <see cref="SafeToRetry"/>, <see cref="NeverRetried"/> or <see cref="Checkable"/>
///   and change a budget with <c>with</c>.
/// - A tool that is not safe to retry has a budget of exactly one attempt; any other budget is
///   refused with <c>AGLC0401-01</c> when the tool is called.
/// </remarks>
/// <param name="Safety">How the tool behaves when its call is repeated.</param>
/// <param name="Budget">The budget of a call.</param>
public sealed record ToolPolicy(ToolSafety Safety, RetryBudget Budget)
{
    /// <summary>
    /// A read, or a write that the target deduplicates: retried within
    /// <see cref="RetryBudget.SafeToRetryTool"/>.
    /// </summary>
    public static ToolPolicy SafeToRetry { get; } = new(ToolSafety.SafeToRetry, RetryBudget.SafeToRetryTool);

    /// <summary>
    /// A write that is made once, and whose unknown outcome stops the run.
    /// </summary>
    public static ToolPolicy NeverRetried { get; } = new(ToolSafety.NeverRetried, RetryBudget.SingleAttempt);

    /// <summary>
    /// A write that is made once, and whose unknown outcome is checked.
    /// </summary>
    public static ToolPolicy Checkable { get; } = new(ToolSafety.Checkable, RetryBudget.SingleAttempt);

    /// <summary>
    /// The budget of the check of a checkable tool. A check is a read, so it is retried.
    /// </summary>
    public RetryBudget CheckBudget { get; init; } = RetryBudget.Check;
}
