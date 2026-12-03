using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.Core.Helpers;
using AgentLedger.Hosting.Models;
using Microsoft.Extensions.DependencyInjection;

namespace AgentLedger.Hosting.Services;

/// <summary>
/// Finds registered workflows by name and creates each one in its own service scope.
/// </summary>
/// <remarks>
/// - The name of a workflow is an instance property, so the catalog creates every registered
///   workflow once, on first use, in a scope that it disposes right after, to learn its name.
/// - Every execution of a run gets a new scope, so a workflow can depend on scoped services such as
///   a <c>DbContext</c>, and its disposable dependencies are disposed when the execution ends.
/// </remarks>
internal sealed class ServiceProviderWorkflowCatalog(
    IServiceScopeFactory scopeFactory,
    IEnumerable<WorkflowRegistration> registrations) : IWorkflowCatalog
{
    private readonly Lazy<Task<Dictionary<string, Type>>> _typesByName = new(() => MapTypesByNameAsync(scopeFactory, registrations));

    public async Task<Type?> FindWorkflowTypeAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var typesByName = await _typesByName.Value;

        return typesByName.GetValueOrDefault(name);
    }

    public async Task<WorkflowScope?> CreateWorkflowScopeAsync(string name, CancellationToken cancellationToken = default)
    {
        var workflowType = await FindWorkflowTypeAsync(name, cancellationToken);
        if (workflowType is null)
        {
            return null;
        }

        var scope = scopeFactory.CreateAsyncScope();
        try
        {
            return new WorkflowScope(scope.ServiceProvider.GetRequiredService(workflowType), scope);
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }

    private static async Task<Dictionary<string, Type>> MapTypesByNameAsync(IServiceScopeFactory scopeFactory, IEnumerable<WorkflowRegistration> registrations)
    {
        // One scope for every name, disposed right after, so neither the instances nor their
        // dependencies stay in the root container.
        await using var scope = scopeFactory.CreateAsyncScope();
        var typesByName = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var workflowType in registrations.Select(registration => registration.WorkflowType).Distinct())
        {
            var name = GetName(scope.ServiceProvider.GetRequiredService(workflowType));
            if (typesByName.TryGetValue(name, out var existingType))
            {
                throw new AgentLedgerException(
                    ErrorCodes.WorkflowNameDuplicated,
                    $"{existingType.Name} and {workflowType.Name} are both registered under the workflow name '{name}'.");
            }

            typesByName[name] = workflowType;
        }

        return typesByName;
    }

    private static string GetName(object workflow)
    {
        var workflowInterface = WorkflowTypes.GetWorkflowInterface(workflow.GetType());

        return (string)workflowInterface.GetProperty(nameof(IWorkflow<object, object>.Name))!.GetValue(workflow)!;
    }
}
