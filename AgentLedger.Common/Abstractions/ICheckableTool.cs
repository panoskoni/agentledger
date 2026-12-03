using AgentLedger.Common.Models;

namespace AgentLedger.Common.Abstractions;

/// <summary>
/// A tool whose calls can be looked up afterwards, so a call whose outcome is unknown is checked
/// instead of made again.
/// </summary>
/// <remarks>
/// Give the tool <see cref="ToolPolicy.Checkable"/>; a tool that implements this interface with
/// another safety is never checked.
/// </remarks>
public interface ICheckableTool<TInput, TOutput> : ITool<TInput, TOutput>
{
    /// <summary>
    /// Finds out whether a call whose outcome is unknown took effect, for example by looking up
    /// <see cref="ToolCall.IdempotencyKey"/> at the target.
    /// </summary>
    /// <remarks>
    /// - The check is a read: it is retried within <see cref="ToolPolicy.CheckBudget"/>, and it must
    ///   never make the call itself.
    /// - Answer <see cref="ToolCheck{TOutput}.NotDone"/> only when the call can no longer take
    ///   effect; a request that may still be on its way makes the answer
    ///   <see cref="ToolCheck{TOutput}.Unknown"/>.
    /// </remarks>
    Task<ToolCheck<TOutput>> CheckAsync(TInput input, ToolCall call, CancellationToken cancellationToken = default);
}
