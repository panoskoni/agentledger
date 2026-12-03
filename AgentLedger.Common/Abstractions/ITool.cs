using AgentLedger.Common.Models;

namespace AgentLedger.Common.Abstractions;

/// <summary>
/// A tool that a workflow calls through
/// <see cref="IWorkflowContext.CallToolAsync{TInput, TOutput}(string, ITool{TInput, TOutput}, TInput, CancellationToken)"/>,
/// so every call is journaled and retried, checked or stopped by the safety of the tool.
/// </summary>
/// <remarks>
/// - Declare the safety honestly: a write that the target does not deduplicate is never safe to
///   retry, because a timeout does not mean that the call failed.
/// - Send <see cref="ToolCall.IdempotencyKey"/> with every call that writes.
/// - Throw <see cref="Exceptions.ToolRejectedException"/> when the target answered that the call did
///   nothing. Any other exception of a tool that is not safe to retry means that the outcome of the
///   call is unknown.
/// - Observe the cancellation token. The timeout of the budget ends the wait for a call that
///   ignores it, but such a call keeps running in the background, and its outcome is unknown.
/// </remarks>
/// <typeparam name="TInput">The input of a call; it is not stored.</typeparam>
/// <typeparam name="TOutput">The output of a call; stored as JSON in the journal.</typeparam>
public interface ITool<TInput, TOutput>
{
    /// <summary>
    /// The name of the tool; it is the step name when the workflow gives none.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// The safety of the tool and the budgets of its calls and checks.
    /// </summary>
    ToolPolicy Policy { get; }

    /// <summary>
    /// Makes the call.
    /// </summary>
    Task<TOutput> InvokeAsync(TInput input, ToolCall call, CancellationToken cancellationToken = default);
}
