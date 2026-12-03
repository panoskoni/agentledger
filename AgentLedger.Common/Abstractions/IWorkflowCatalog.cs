using AgentLedger.Common.Models;

namespace AgentLedger.Common.Abstractions;

/// <summary>
/// Finds the workflow that a stored run belongs to, so the run can be resumed.
/// </summary>
public interface IWorkflowCatalog
{
    /// <summary>
    /// Creates the workflow registered under <paramref name="name"/> for one execution of a run, or
    /// returns <c>null</c> when no workflow has the name.
    /// </summary>
    /// <remarks>
    /// The runner disposes the returned scope once the execution ends, and with it the services the
    /// workflow was created with.
    /// </remarks>
    Task<WorkflowScope?> CreateWorkflowScopeAsync(string name, CancellationToken cancellationToken = default);
}
