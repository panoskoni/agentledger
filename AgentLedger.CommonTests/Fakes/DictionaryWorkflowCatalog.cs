using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Models;

namespace AgentLedger.CommonTests.Fakes;

/// <summary>
/// A workflow catalog backed by a dictionary, for tests that run without a service provider.
/// </summary>
/// <remarks>
/// A workflow is added under its name; adding another workflow with the same name replaces it, the
/// way a new version of the code replaces the old one.
/// </remarks>
public sealed class DictionaryWorkflowCatalog : IWorkflowCatalog
{
    private readonly Dictionary<string, object> _workflows = new(StringComparer.Ordinal);

    public DictionaryWorkflowCatalog Add<TInput, TOutput>(IWorkflow<TInput, TOutput> workflow)
    {
        _workflows[workflow.Name] = workflow;

        return this;
    }

    public Task<Type?> FindWorkflowTypeAsync(string name, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_workflows.GetValueOrDefault(name)?.GetType());
    }

    public Task<WorkflowScope?> CreateWorkflowScopeAsync(string name, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_workflows.TryGetValue(name, out var workflow) ? new WorkflowScope(workflow) : null);
    }
}
