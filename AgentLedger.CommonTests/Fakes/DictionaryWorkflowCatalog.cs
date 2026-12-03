using AgentLedger.Common.Abstractions;

namespace AgentLedger.CommonTests.Fakes;

/// <summary>
/// A workflow catalog backed by a dictionary, for tests that run without a service provider.
/// </summary>
public sealed class DictionaryWorkflowCatalog : IWorkflowCatalog
{
    private readonly Dictionary<string, object> _workflows = new(StringComparer.Ordinal);

    public DictionaryWorkflowCatalog Add<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow)
    {
        _workflows[workflow.Name] = workflow;

        return this;
    }

    public object? FindWorkflow(string name)
    {
        return _workflows.GetValueOrDefault(name);
    }
}
