namespace AgentLedger.Common.Models;

/// <summary>
/// How a tool behaves when its call is repeated, which decides what happens after a call fails.
/// </summary>
/// <remarks>
/// A store may save the number, so every value is fixed and a value is never renumbered.
/// </remarks>
public enum ToolSafety
{
    /// <summary>
    /// A read, or a write that the target deduplicates with the idempotency key of the call. A call
    /// that fails is retried within the budget of the tool.
    /// </summary>
    SafeToRetry = 0,

    /// <summary>
    /// A write that the target does not deduplicate. The call is made once, and a call that ends
    /// without an answer is an unknown outcome: the run stops instead of calling the tool again.
    /// </summary>
    NeverRetried = 1,

    /// <summary>
    /// A write that is made once but can be looked up afterwards. A call that ends without an answer
    /// is checked, and the check decides whether the call took effect.
    /// </summary>
    Checkable = 2
}
