using AgentLedger.Common.Abstractions;

namespace AgentLedger.CommonTests.Workflows;

/// <summary>
/// A workflow whose body is a delegate, so a test can write the workflow next to its assertions.
/// </summary>
public sealed class DelegateWorkflow<TInput, TOutput>(
    string name,
    Func<IWorkflowContext, TInput, CancellationToken, Task<TOutput>> body) : IWorkflow<TInput, TOutput>
{
    public string Name { get; } = name;

    public Task<TOutput> RunAsync(IWorkflowContext context, TInput input, CancellationToken cancellationToken = default)
    {
        return body(context, input, cancellationToken);
    }
}
