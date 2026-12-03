using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Models;

namespace AgentLedger.CommonTests.Tools;

/// <summary>
/// A tool whose call is a delegate, so a test can write the tool next to its assertions.
/// </summary>
public sealed class DelegateTool<TInput, TOutput>(
    string name,
    ToolPolicy policy,
    Func<TInput, ToolCall, CancellationToken, Task<TOutput>> invoke) : ITool<TInput, TOutput>
{
    public string Name { get; } = name;

    public ToolPolicy Policy { get; } = policy;

    public Task<TOutput> InvokeAsync(TInput input, ToolCall call, CancellationToken cancellationToken = default)
    {
        return invoke(input, call, cancellationToken);
    }
}
