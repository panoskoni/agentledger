using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Hosting.Models;
using Microsoft.Extensions.DependencyInjection;

namespace AgentLedger.Hosting.Services;

/// <summary>
/// Finds registered workflows by name through the host's service provider.
/// </summary>
/// <remarks>
/// The name of a workflow is an instance property, so the catalog resolves every registered
/// workflow once, on first use, to learn its name.
/// </remarks>
internal sealed class ServiceProviderWorkflowCatalog : IWorkflowCatalog
{
    private readonly IServiceProvider _services;
    private readonly Lazy<Dictionary<string, Type>> _typesByName;

    public ServiceProviderWorkflowCatalog(IServiceProvider services, IEnumerable<WorkflowRegistration> registrations)
    {
        _services = services;
        var registrationList = registrations.ToArray();
        _typesByName = new Lazy<Dictionary<string, Type>>(() => MapTypesByName(registrationList));
    }

    public object? FindWorkflow(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return _typesByName.Value.TryGetValue(name, out var workflowType)
            ? _services.GetRequiredService(workflowType)
            : null;
    }

    private Dictionary<string, Type> MapTypesByName(WorkflowRegistration[] registrations)
    {
        var typesByName = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var workflowType in registrations.Select(registration => registration.WorkflowType).Distinct())
        {
            var name = GetName(_services.GetRequiredService(workflowType));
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
        var workflowInterface = workflow.GetType()
            .GetInterfaces()
            .First(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IWorkflow<,>));

        return (string)workflowInterface.GetProperty(nameof(IWorkflow<object, object>.Name))!.GetValue(workflow)!;
    }
}
